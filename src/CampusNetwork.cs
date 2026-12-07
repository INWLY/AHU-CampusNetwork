using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Xml;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

[assembly: AssemblyTitle("AHU校园网自动登录助手")]
[assembly: AssemblyDescription("AHU校园网 (172.16.253.3) 图形化自动认证与断线重连工具")]
[assembly: AssemblyVersion("1.1.2.0")]
[assembly: AssemblyFileVersion("1.1.2.0")]

namespace CampusWifiApp
{
    internal enum VisualState
    {
        Stopped,
        Online,
        Working,
        Warning,
        Error
    }

    internal sealed class SavedCredential
    {
        public string Username;
        public string Password;
    }

    internal sealed class PortalSession
    {
        public bool Reachable;
        public bool PortalOnline;
        public string ClientIp;
        public string ClientMac;
        public string Error;
    }

    internal sealed class LoginResult
    {
        public bool Accepted;
        public bool AlreadyOnline;
        public bool IsAuthError;
        public string Code;
        public string Message;
    }

    internal sealed class LogoutResult
    {
        public bool Success;
        public bool AlreadyOffline;
        public string Message;
    }

    internal sealed class UpdateCheckResult
    {
        public bool Success;
        public bool HasUpdate;
        public bool IsUrgent;
        public string CurrentVersion;
        public string LatestVersion;
        public string TagName;
        public string ReleaseTitle;
        public string DownloadUrl;
        public string ReleasePageUrl;
        public string ReleaseNotes;
        public string Error;
    }

    internal static class AppUpdater
    {
        public const string CurrentVersion = "1.1.2";
        public const string ReleasesLatestUrl = "https://github.com/INWLY/AHU-CampusNetwork/releases/latest";
        private const string ReleasesApiUrl = "https://api.github.com/repos/INWLY/AHU-CampusNetwork/releases/latest";

        public static void EnsureTls12()
        {
            try
            {
                ServicePointManager.SecurityProtocol =
                    ServicePointManager.SecurityProtocol |
                    (SecurityProtocolType)3072 | // TLS 1.2
                    (SecurityProtocolType)768;   // TLS 1.1
            }
            catch
            {
            }
        }

        public static void CleanupResidualFiles()
        {
            try
            {
                string tmpExe = Path.Combine(AppPaths.ExeDir, "CampusNetwork.exe.update.tmp");
                if (File.Exists(tmpExe)) File.Delete(tmpExe);
            }
            catch { }
            try
            {
                string cmdFile = Path.Combine(AppPaths.StateDir, "apply-update.cmd");
                if (File.Exists(cmdFile)) File.Delete(cmdFile);
            }
            catch { }
        }

        public static int CompareVersions(string a, string b)
        {
            int[] pa = ParseVersionParts(a);
            int[] pb = ParseVersionParts(b);
            int len = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < len; i++)
            {
                int va = i < pa.Length ? pa[i] : 0;
                int vb = i < pb.Length ? pb[i] : 0;
                if (va != vb) return va < vb ? -1 : 1;
            }
            return 0;
        }

        private static int[] ParseVersionParts(string ver)
        {
            if (string.IsNullOrWhiteSpace(ver)) return new int[] { 0 };
            string clean = ver.Trim().TrimStart('v', 'V');
            int dash = clean.IndexOf('-');
            if (dash > 0) clean = clean.Substring(0, dash);
            string[] segs = clean.Split('.');
            int[] nums = new int[segs.Length];
            for (int i = 0; i < segs.Length; i++)
            {
                int v;
                int.TryParse(segs[i], out v);
                nums[i] = v;
            }
            return nums;
        }

        private static bool DetectUrgentUpdate(string title, string notes)
        {
            string titleLower = (title ?? "").ToLowerInvariant();
            string notesLower = (notes ?? "").ToLowerInvariant();
            string[] strictMarkers = new string[]
            {
                "[urgent]", "[force]", "[critical]",
                "[紧急更新]", "[强制更新]", "【紧急更新】", "【强制更新】"
            };
            for (int i = 0; i < strictMarkers.Length; i++)
            {
                if (titleLower.IndexOf(strictMarkers[i], StringComparison.OrdinalIgnoreCase) >= 0 ||
                    notesLower.IndexOf(strictMarkers[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            if (titleLower.IndexOf("紧急更新", StringComparison.OrdinalIgnoreCase) >= 0 ||
                titleLower.IndexOf("强制更新", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            return false;
        }

        public static UpdateCheckResult CheckForUpdate()
        {
            EnsureTls12();
            UpdateCheckResult res = new UpdateCheckResult
            {
                CurrentVersion = CurrentVersion,
                ReleasePageUrl = ReleasesLatestUrl
            };

            string tag = "";
            string releaseTitle = "";
            string downloadUrl = "";
            string notes = "";

            // 1. 优先通过 /releases/latest 的 302 Location 获取最新版本号（不受 GitHub API 每小时 60 次限流影响；短暂 TLS 抖动自动重试一次）
            for (int attempt = 0; attempt < 2 && string.IsNullOrEmpty(tag); attempt++)
            {
                if (attempt > 0) Thread.Sleep(1200);
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(ReleasesLatestUrl);
                    req.Method = "GET";
                    req.AllowAutoRedirect = false;
                    req.Timeout = 8000;
                    req.ReadWriteTimeout = 8000;
                    req.UserAgent = "AHU-CampusNetwork/" + CurrentVersion;
                    HttpWebResponse resp = null;
                    try { resp = (HttpWebResponse)req.GetResponse(); }
                    catch (WebException wex) { resp = wex.Response as HttpWebResponse; }

                    if (resp != null)
                    {
                        try
                        {
                            string loc = resp.Headers["Location"] ?? "";
                            Match m = Regex.Match(loc, @"/releases/tag/([^/?#]+)", RegexOptions.IgnoreCase);
                            if (m.Success)
                            {
                                tag = Uri.UnescapeDataString(m.Groups[1].Value.Trim());
                                res.ReleasePageUrl = "https://github.com/INWLY/AHU-CampusNetwork/releases/tag/" + tag;
                                downloadUrl = "https://github.com/INWLY/AHU-CampusNetwork/releases/download/" + tag + "/CampusNetwork.exe";
                            }
                        }
                        finally
                        {
                            try { resp.Close(); } catch { }
                        }
                    }
                }
                catch
                {
                }
            }

            // 2. 补充请求 GitHub API（获取标题、紧急标记、精确 .exe 资产地址与更新日志；限流时自动忽略）
            try
            {
                HttpWebRequest apiReq = (HttpWebRequest)WebRequest.Create(ReleasesApiUrl);
                apiReq.Method = "GET";
                apiReq.Timeout = string.IsNullOrEmpty(tag) ? 7000 : 4000;
                apiReq.ReadWriteTimeout = 5000;
                apiReq.Accept = "application/vnd.github+json";
                apiReq.UserAgent = "AHU-CampusNetwork/" + CurrentVersion;
                using (HttpWebResponse apiResp = (HttpWebResponse)apiReq.GetResponse())
                using (Stream st = apiResp.GetResponseStream())
                using (StreamReader sr = new StreamReader(st, Encoding.UTF8))
                {
                    string json = sr.ReadToEnd();
                    Match mTag = Regex.Match(json, @"""tag_name""\s*:\s*""([^""]+)""");
                    if (mTag.Success && string.IsNullOrEmpty(tag))
                    {
                        tag = mTag.Groups[1].Value.Trim();
                        res.ReleasePageUrl = "https://github.com/INWLY/AHU-CampusNetwork/releases/tag/" + tag;
                    }
                    int assetsPos = json.IndexOf("\"assets\"", StringComparison.Ordinal);
                    string headerJson = assetsPos > 0 ? json.Substring(0, assetsPos) : json;
                    Match mName = Regex.Match(headerJson, @"""name""\s*:\s*""((?:\\.|[^""\\])*)""");
                    if (mName.Success)
                    {
                        releaseTitle = UnescapeJsonString(mName.Groups[1].Value);
                    }
                    Match mExe = Regex.Match(json, @"""browser_download_url""\s*:\s*""(https://[^""]+\.exe)""", RegexOptions.IgnoreCase);
                    if (mExe.Success)
                    {
                        downloadUrl = mExe.Groups[1].Value.Replace("\\/", "/");
                    }
                    Match mBody = Regex.Match(json, @"""body""\s*:\s*""((?:\\.|[^""\\])*)""");
                    if (mBody.Success)
                    {
                        notes = UnescapeJsonString(mBody.Groups[1].Value);
                    }
                }
            }
            catch
            {
            }

            // 3. 当 GitHub API 限流导致未拿到标题/说明时，回退读取 Release 网页标题以保留“紧急更新”标记识别
            if (!string.IsNullOrEmpty(tag) && string.IsNullOrEmpty(releaseTitle) && string.IsNullOrEmpty(notes))
            {
                try
                {
                    HttpWebRequest pageReq = (HttpWebRequest)WebRequest.Create(res.ReleasePageUrl);
                    pageReq.Method = "GET";
                    pageReq.Timeout = 5000;
                    pageReq.ReadWriteTimeout = 5000;
                    pageReq.UserAgent = "AHU-CampusNetwork/" + CurrentVersion;
                    using (HttpWebResponse pageResp = (HttpWebResponse)pageReq.GetResponse())
                    using (Stream st = pageResp.GetResponseStream())
                    using (StreamReader sr = new StreamReader(st, Encoding.UTF8))
                    {
                        char[] buf = new char[16384];
                        int read = sr.Read(buf, 0, buf.Length);
                        string html = read > 0 ? new string(buf, 0, read) : "";
                        Match mTitle = Regex.Match(html, @"<title>([^<]+)</title>", RegexOptions.IgnoreCase);
                        if (mTitle.Success)
                        {
                            releaseTitle = mTitle.Groups[1].Value.Trim();
                        }
                        Match mDesc = Regex.Match(html, @"<meta\s+name=""description""\s+content=""([^""]*)""", RegexOptions.IgnoreCase);
                        if (mDesc.Success)
                        {
                            notes = mDesc.Groups[1].Value.Trim();
                        }
                    }
                }
                catch
                {
                }
            }

            if (string.IsNullOrEmpty(tag))
            {
                res.Success = false;
                res.Error = "无法连接到 GitHub 检查更新，请检查网络连接（或开启代理后重试）。";
                return res;
            }

            string normalizedLatest = tag.TrimStart('v', 'V');
            if (string.IsNullOrEmpty(downloadUrl))
            {
                downloadUrl = "https://github.com/INWLY/AHU-CampusNetwork/releases/download/" + tag + "/CampusNetwork.exe";
            }

            res.Success = true;
            res.TagName = tag;
            res.ReleaseTitle = releaseTitle;
            res.LatestVersion = normalizedLatest;
            res.DownloadUrl = downloadUrl;
            res.ReleaseNotes = notes;
            res.HasUpdate = CompareVersions(CurrentVersion, normalizedLatest) < 0;
            res.IsUrgent = res.HasUpdate && DetectUrgentUpdate(releaseTitle, notes);
            return res;
        }

        private static string UnescapeJsonString(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            StringBuilder sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '\\' && i + 1 < raw.Length)
                {
                    char n = raw[++i];
                    if (n == 'n') sb.Append('\n');
                    else if (n == 'r') { }
                    else if (n == 't') sb.Append('\t');
                    else if (n == '"' || n == '\\' || n == '/') sb.Append(n);
                    else if (n == 'u' && i + 4 < raw.Length)
                    {
                        int code;
                        if (int.TryParse(raw.Substring(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out code))
                        {
                            sb.Append((char)code);
                            i += 4;
                        }
                    }
                    else sb.Append(n);
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString().Trim();
        }

        public static string DownloadUpdateFile(string downloadUrl, Action<int> onPercent)
        {
            EnsureTls12();
            string tmpPath = Path.Combine(AppPaths.ExeDir, "CampusNetwork.exe.update.tmp");
            if (File.Exists(tmpPath))
            {
                try { File.Delete(tmpPath); } catch { }
            }

            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(downloadUrl);
            req.Method = "GET";
            req.AllowAutoRedirect = true;
            req.Timeout = 20000;
            req.ReadWriteTimeout = 30000;
            req.UserAgent = "AHU-CampusNetwork/" + CurrentVersion;

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                if ((int)resp.StatusCode != 200)
                {
                    throw new InvalidOperationException("下载更新失败 (HTTP " + (int)resp.StatusCode + ")。");
                }
                long total = resp.ContentLength;
                long received = 0;
                int lastPct = -1;

                using (Stream src = resp.GetResponseStream())
                using (FileStream dst = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] buf = new byte[16384];
                    int read;
                    while ((read = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        dst.Write(buf, 0, read);
                        received += read;
                        if (total > 0 && onPercent != null)
                        {
                            int pct = (int)Math.Min(100, (received * 100L) / total);
                            if (pct != lastPct)
                            {
                                lastPct = pct;
                                onPercent(pct);
                            }
                        }
                    }
                }
            }

            // 校验是否为合法 Windows PE 可执行文件（防止误下到错误网页覆盖主程序）
            FileInfo fi = new FileInfo(tmpPath);
            if (!fi.Exists || fi.Length < 50 * 1024)
            {
                try { File.Delete(tmpPath); } catch { }
                throw new InvalidOperationException("下载的安装包不完整，已取消替换。");
            }
            byte[] magic = new byte[2];
            using (FileStream fs = new FileStream(tmpPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                fs.Read(magic, 0, 2);
            }
            if (magic[0] != 0x4D || magic[1] != 0x5A)
            {
                try { File.Delete(tmpPath); } catch { }
                throw new InvalidOperationException("下载的文件不是有效的 Windows 程序，已取消替换。");
            }

            return tmpPath;
        }

        public static void LaunchReplaceAndRestart(string newExePath)
        {
            AppPaths.EnsureStateDir();
            string scriptPath = Path.Combine(AppPaths.StateDir, "apply-update.cmd");
            int pid = Process.GetCurrentProcess().Id;
            string currentExe = AppPaths.ExePath;

            string script =
                "@echo off\r\n" +
                "chcp 65001 >nul\r\n" +
                "set \"PID=%~1\"\r\n" +
                "set \"SRC=%~2\"\r\n" +
                "set \"DST=%~3\"\r\n" +
                "set /a COUNT=0\r\n" +
                ":waitloop\r\n" +
                "tasklist /FI \"PID eq %PID%\" 2>nul | find \"%PID%\" >nul\r\n" +
                "if not errorlevel 1 (\r\n" +
                "  set /a COUNT+=1\r\n" +
                "  if %COUNT% LSS 40 (\r\n" +
                "    ping -n 1 -w 300 127.0.0.1 >nul\r\n" +
                "    goto waitloop\r\n" +
                "  )\r\n" +
                ")\r\n" +
                "set /a RETRY=0\r\n" +
                ":moveloop\r\n" +
                "move /Y \"%SRC%\" \"%DST%\" >nul 2>&1\r\n" +
                "if errorlevel 1 (\r\n" +
                "  set /a RETRY+=1\r\n" +
                "  if %RETRY% LSS 20 (\r\n" +
                "    ping -n 1 -w 300 127.0.0.1 >nul\r\n" +
                "    goto moveloop\r\n" +
                "  )\r\n" +
                "  exit /b 1\r\n" +
                ")\r\n" +
                "start \"\" \"%DST%\"\r\n" +
                "del /F /Q \"%~f0\" >nul 2>&1\r\n";

            File.WriteAllText(scriptPath, script, new UTF8Encoding(false));

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            psi.Arguments = "/c \"\"" + scriptPath + "\" " + pid + " \"" + newExePath + "\" \"" + currentExe + "\"\"";
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(psi);
        }
    }

    internal static class AppPaths
    {
        public static readonly string ExePath = Assembly.GetExecutingAssembly().Location;
        public static readonly string ExeDir = Path.GetDirectoryName(ExePath) ?? AppDomain.CurrentDomain.BaseDirectory;
        public static readonly string StateDir = Path.Combine(ExeDir, "data");
        public static readonly string CredentialPath = Path.Combine(StateDir, "credential.xml");
        public static readonly string SettingsPath = Path.Combine(StateDir, "gui-settings.ini");
        public static readonly string LogPath = Path.Combine(StateDir, "monitor.log");
        public static readonly string ResumeMonitorFlagPath = Path.Combine(StateDir, "resume-monitor.flag");

        public static void EnsureStateDir()
        {
            if (!Directory.Exists(StateDir))
            {
                Directory.CreateDirectory(StateDir);
            }
        }
    }

    internal static class AppLogger
    {
        private static readonly object Sync = new object();
        private const int RetentionDays = 30;
        private static DateTime _lastPruneDate = DateTime.MinValue;

        public static void PruneExpiredLogs()
        {
            lock (Sync)
            {
                PruneExpiredLogsLocked();
            }
        }

        private static void PruneExpiredLogsLocked()
        {
            try
            {
                _lastPruneDate = DateTime.Today;
                string oldPath = AppPaths.LogPath + ".old";
                if (File.Exists(oldPath))
                {
                    try { File.Delete(oldPath); } catch { }
                }
                if (!File.Exists(AppPaths.LogPath)) return;

                DateTime cutoff = DateTime.Today.AddDays(-RetentionDays);
                DateTime fileTime = File.GetLastWriteTime(AppPaths.LogPath);
                string[] allLines = File.ReadAllLines(AppPaths.LogPath, Encoding.UTF8);
                List<string> kept = new List<string>(allLines.Length);
                bool changed = false;

                for (int i = 0; i < allLines.Length; i++)
                {
                    string line = allLines[i];
                    if (string.IsNullOrWhiteSpace(line)) { changed = true; continue; }

                    DateTime entryDate;
                    if (line.Length >= 10 && DateTime.TryParseExact(
                            line.Substring(0, 10), "yyyy-MM-dd",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out entryDate))
                    {
                        if (entryDate >= cutoff)
                        {
                            kept.Add(line);
                        }
                        else
                        {
                            changed = true;
                        }
                    }
                    else if (fileTime >= cutoff)
                    {
                        kept.Add(line);
                    }
                    else
                    {
                        changed = true;
                    }
                }

                // 额外体积保护：单文件最多保留最近 2000 条
                if (kept.Count > 2000)
                {
                    kept.RemoveRange(0, kept.Count - 2000);
                    changed = true;
                }

                if (changed)
                {
                    string tempPath = AppPaths.LogPath + ".prune.tmp";
                    File.WriteAllLines(tempPath, kept.ToArray(), new UTF8Encoding(false));
                    File.Replace(tempPath, AppPaths.LogPath, null);
                }
            }
            catch
            {
            }
        }

        public static string Append(string message)
        {
            string fileLine = string.Format("{0:yyyy-MM-dd HH:mm:ss} {1}", DateTime.Now, message);
            lock (Sync)
            {
                try
                {
                    AppPaths.EnsureStateDir();
                    if (_lastPruneDate != DateTime.Today)
                    {
                        PruneExpiredLogsLocked();
                    }
                    File.AppendAllText(AppPaths.LogPath, fileLine + Environment.NewLine, new UTF8Encoding(false));
                    FileInfo fi = new FileInfo(AppPaths.LogPath);
                    if (fi.Exists && fi.Length > 512 * 1024)
                    {
                        PruneExpiredLogsLocked();
                    }
                }
                catch
                {
                }
            }
            return fileLine;
        }

        public static List<string> ReadRecent(int maxLines)
        {
            List<string> result = new List<string>();
            lock (Sync)
            {
                try
                {
                    if (!File.Exists(AppPaths.LogPath)) return result;
                    Queue<string> queue = new Queue<string>();
                    using (FileStream fs = new FileStream(AppPaths.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        string line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            if (queue.Count >= maxLines) queue.Dequeue();
                            queue.Enqueue(line);
                        }
                    }
                    foreach (string item in queue)
                    {
                        result.Add(item);
                    }
                }
                catch
                {
                }
            }
            return result;
        }
    }

    internal static class SettingsStore
    {
        public static int LoadIntervalSeconds()
        {
            try
            {
                if (File.Exists(AppPaths.SettingsPath))
                {
                    foreach (string raw in File.ReadAllLines(AppPaths.SettingsPath, Encoding.UTF8))
                    {
                        if (raw.StartsWith("IntervalSeconds=", StringComparison.OrdinalIgnoreCase))
                        {
                            int val;
                            if (int.TryParse(raw.Substring("IntervalSeconds=".Length).Trim(), out val) && val >= 5 && val <= 120)
                            {
                                return val;
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return 10;
        }

        public static void SaveIntervalSeconds(int seconds)
        {
            try
            {
                AppPaths.EnsureStateDir();
                File.WriteAllText(AppPaths.SettingsPath, "IntervalSeconds=" + seconds + Environment.NewLine, new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        public static void SetResumeMonitorAfterUpdate(bool enable)
        {
            try
            {
                if (enable)
                {
                    AppPaths.EnsureStateDir();
                    File.WriteAllText(AppPaths.ResumeMonitorFlagPath, "1", new UTF8Encoding(false));
                }
                else if (File.Exists(AppPaths.ResumeMonitorFlagPath))
                {
                    File.Delete(AppPaths.ResumeMonitorFlagPath);
                }
            }
            catch
            {
            }
        }

        public static bool ConsumeResumeMonitorAfterUpdate()
        {
            try
            {
                if (!File.Exists(AppPaths.ResumeMonitorFlagPath)) return false;
                try { File.Delete(AppPaths.ResumeMonitorFlagPath); } catch { }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    internal static class CredentialStore
    {
        public static bool Exists()
        {
            return File.Exists(AppPaths.CredentialPath);
        }

        public static SavedCredential Load()
        {
            if (!File.Exists(AppPaths.CredentialPath)) return null;
            try
            {
                XmlDocument doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.Load(AppPaths.CredentialPath);
                XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
                ns.AddNamespace("p", "http://schemas.microsoft.com/powershell/2004/04");

                XmlNode userNode = doc.SelectSingleNode("//p:S[@N='UserName']", ns);
                XmlNode passNode = doc.SelectSingleNode("//p:SS[@N='Password']", ns);
                if (userNode == null || passNode == null) return null;

                string user = (userNode.InnerText ?? "").Trim();
                string hex = (passNode.InnerText ?? "").Trim();
                if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(hex) || (hex.Length % 2) != 0)
                {
                    return null;
                }

                byte[] encrypted = new byte[hex.Length / 2];
                for (int i = 0; i < encrypted.Length; i++)
                {
                    encrypted[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                }

                byte[] decrypted = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                string password = Encoding.Unicode.GetString(decrypted);
                Array.Clear(decrypted, 0, decrypted.Length);

                if (string.IsNullOrEmpty(password)) return null;
                return new SavedCredential { Username = user, Password = password };
            }
            catch
            {
                return null;
            }
        }

        public static void Save(string username, string password)
        {
            if (string.IsNullOrWhiteSpace(username)) throw new ArgumentException("账号不能为空。");
            if (string.IsNullOrEmpty(password)) throw new ArgumentException("密码不能为空。");

            AppPaths.EnsureStateDir();
            byte[] plain = Encoding.Unicode.GetBytes(password);
            byte[] encrypted;
            try
            {
                encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
            }

            StringBuilder hex = new StringBuilder(encrypted.Length * 2);
            for (int i = 0; i < encrypted.Length; i++)
            {
                hex.Append(encrypted[i].ToString("x2"));
            }

            // Write 100% PowerShell Export-Clixml compatible PSCredential XML
            string escapedUser = SecurityElement.Escape(username.Trim());
            string xml =
                "<Objs Version=\"1.1.0.1\" xmlns=\"http://schemas.microsoft.com/powershell/2004/04\">\r\n" +
                "  <Obj RefId=\"0\">\r\n" +
                "    <TN RefId=\"0\">\r\n" +
                "      <T>System.Management.Automation.PSCredential</T>\r\n" +
                "      <T>System.Object</T>\r\n" +
                "    </TN>\r\n" +
                "    <ToString>System.Management.Automation.PSCredential</ToString>\r\n" +
                "    <Props>\r\n" +
                "      <S N=\"UserName\">" + escapedUser + "</S>\r\n" +
                "      <SS N=\"Password\">" + hex.ToString() + "</SS>\r\n" +
                "    </Props>\r\n" +
                "  </Obj>\r\n" +
                "</Objs>\r\n";

            string tempPath = Path.Combine(AppPaths.StateDir, "credential-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(tempPath, xml, new UTF8Encoding(false));
                if (File.Exists(AppPaths.CredentialPath))
                {
                    File.Replace(tempPath, AppPaths.CredentialPath, null);
                }
                else
                {
                    File.Move(tempPath, AppPaths.CredentialPath);
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }
        }
    }

    internal static class AutostartManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "CampusNetwork";
        private const string LegacyRunValueName = "CampusWifi";
        private const string LegacyTaskName = "CampusWifi Auto Login";

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunValueName);
                    string s = val as string;
                    if (string.IsNullOrWhiteSpace(s)) return false;
                    string exePath = ExtractExePath(s);
                    return !string.IsNullOrEmpty(exePath) && File.Exists(exePath);
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SyncCurrentPathIfEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    string s = key.GetValue(RunValueName) as string;
                    if (string.IsNullOrWhiteSpace(s)) return;
                    string expected = "\"" + AppPaths.ExePath + "\" --tray";
                    if (!string.Equals(s.Trim(), expected, StringComparison.OrdinalIgnoreCase))
                    {
                        key.SetValue(RunValueName, expected, RegistryValueKind.String);
                    }
                }
            }
            catch
            {
            }
        }

        public static void SetEnabled(bool enable)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (key == null) throw new InvalidOperationException("无法访问当前用户的开机启动注册表项。");
                if (key.GetValue(LegacyRunValueName) != null)
                {
                    key.DeleteValue(LegacyRunValueName, false);
                }
                if (enable)
                {
                    // 纯便携模式：直接指向当前目录的 exe，不向 AppData 复制文件
                    key.SetValue(RunValueName, "\"" + AppPaths.ExePath + "\" --tray", RegistryValueKind.String);
                }
                else
                {
                    if (key.GetValue(RunValueName) != null)
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }

            // 异步清理旧版计划任务，避免阻塞界面线程
            Task.Run(delegate { RemoveLegacyTaskSilently(); });
        }

        private static string ExtractExePath(string cmd)
        {
            cmd = cmd.Trim();
            if (cmd.StartsWith("\""))
            {
                int end = cmd.IndexOf('"', 1);
                if (end > 1) return cmd.Substring(1, end - 1);
            }
            int sp = cmd.IndexOf(' ');
            return sp > 0 ? cmd.Substring(0, sp) : cmd;
        }

        public static void RemoveLegacyTaskSilently()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(
                    Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
                    "/Delete /TN \"" + LegacyTaskName + "\" /F");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(2500);
                }
            }
            catch
            {
            }
        }
    }

    internal sealed class PortalConfig
    {
        public int EpHttpPort = 803;
        public bool PageDataEncrypt = true;
        public int EncryptionType = 1; // 0 = IP, 1 = SecretKey
        public string SecretKey = "drcom";
        public string ProgramIndex = "Ybx2i91796459807";
        public string PageIndex = "G2rfQ31796459860";
        public string LoginMethod = "1";
        public bool NoFilterAccAndPwd = true;
        public bool AccountPrefix = false;
        public string AccountSuffix = "";
        public string RegisterMode = "1";
        public string AcLogout = "1";
    }

    internal static class CampusPortalClient
    {
        private const string PortalHost = "172.16.253.3";
        private const string PortalBase = "http://172.16.253.3";
        private const string LegacyLoginBase = "http://172.16.253.3:801/eportal/?c=Portal&a=login";
        private const string SelfBase = "http://172.16.254.19:8080/Self";
        private const string JsVersion = "4.5.2";

        // 严格使用 IPv4 探测非白名单公网 HTTPS 跳转，彻底杜绝校园网免费 IPv6 或系统白名单导致的“假在线”误判
        private static readonly string[] ProbeHosts = new string[]
        {
            "www.qq.com",
            "www.bilibili.com",
            "www.taobao.com"
        };

        private static readonly Random Rng = new Random();
        private static readonly Encoding Gbk = Encoding.GetEncoding(936);
        private static readonly UTF8Encoding Utf8Strict = new UTF8Encoding(false, true);

        private static int NextRandom()
        {
            lock (Rng) { return Rng.Next(500, 10500); }
        }

        private static int ComputeXorKey(string keyStr)
        {
            int ret = 0;
            if (!string.IsNullOrEmpty(keyStr))
            {
                for (int i = 0; i < keyStr.Length; i++)
                {
                    ret ^= (int)keyStr[i];
                }
            }
            return ret;
        }

        private static string XorHexEncode(string value, int key)
        {
            if (string.IsNullOrEmpty(value)) return "";
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            StringBuilder sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(((bytes[i] ^ key) & 0xFF).ToString("x2"));
            }
            return sb.ToString();
        }

        private static string ToBase64Utf8(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        }

        private static PortalConfig FetchPortalConfig(string clientIp)
        {
            PortalConfig cfg = new PortalConfig();

            // 1. 动态读取 a41.js 中的端口与传输加密参数，防止后台再次调整端口或密钥
            try
            {
                int code;
                string js = DirectGetText(PortalBase + "/a41.js", 4000, out code);
                if (code == 200 && !string.IsNullOrEmpty(js))
                {
                    Match mPort = Regex.Match(js, @"var\s+epHTTPPort\s*=\s*['""]?(\d+)['""]?\s*;");
                    int portVal;
                    if (mPort.Success && int.TryParse(mPort.Groups[1].Value, out portVal) && portVal > 0 && portVal <= 65535)
                    {
                        cfg.EpHttpPort = portVal;
                    }

                    Match mEnc = Regex.Match(js, @"var\s+page_data_encrypt\s*=\s*['""]?(\d+)['""]?\s*;");
                    if (mEnc.Success) cfg.PageDataEncrypt = (mEnc.Groups[1].Value == "1");

                    Match mType = Regex.Match(js, @"var\s+encryption_type\s*=\s*['""]?(\d+)['""]?\s*;");
                    int encTypeVal;
                    if (mType.Success && int.TryParse(mType.Groups[1].Value, out encTypeVal))
                    {
                        cfg.EncryptionType = encTypeVal;
                    }

                    Match mKey = Regex.Match(js, @"var\s+secret_key\s*=\s*['""]([^'""]*)['""]\s*;");
                    if (mKey.Success) cfg.SecretKey = mKey.Groups[1].Value;
                }
            }
            catch
            {
            }

            // 2. 动态读取 loadConfig 中的方案索引、页面索引与账号编码标志
            try
            {
                int code;
                string cfgUrl = "http://" + PortalHost + ":" + cfg.EpHttpPort +
                    "/eportal/portal/page/loadConfig?callback=dr1002" +
                    "&program_index=&wlan_vlan_id=0" +
                    "&wlan_user_ip=" + Uri.EscapeDataString(ToBase64Utf8(clientIp ?? "")) +
                    "&wlan_user_ipv6=&wlan_user_ssid=&wlan_user_areaid=&wlan_ac_ip=&wlan_ap_mac=000000000000&gw_id=" +
                    "&jsVersion=4.X&v=" + NextRandom() + "&lang=zh";
                string body = DirectGetText(cfgUrl, 4000, out code);
                if (code == 200)
                {
                    Match m = Regex.Match(body, @"dr1002\s*\(\s*(\{.*\})\s*\)", RegexOptions.Singleline);
                    if (m.Success)
                    {
                        string json = m.Groups[1].Value;
                        string progIdx = JsonValue(json, "program_index");
                        string pageIdx = JsonValue(json, "page_index");
                        string loginMethod = JsonValue(json, "login_method");
                        string noFilter = JsonValue(json, "no_filter_accandpwd");
                        string acctPrefix = JsonValue(json, "account_prefix");
                        string acctSuffix = JsonValue(json, "account_suffix");
                        string regMode = JsonValue(json, "register_mode");
                        string acLogout = JsonValue(json, "ac_logout");

                        if (!string.IsNullOrEmpty(progIdx)) cfg.ProgramIndex = progIdx;
                        if (!string.IsNullOrEmpty(pageIdx)) cfg.PageIndex = pageIdx;
                        if (!string.IsNullOrEmpty(loginMethod)) cfg.LoginMethod = loginMethod;
                        if (!string.IsNullOrEmpty(noFilter)) cfg.NoFilterAccAndPwd = (noFilter == "1");
                        if (!string.IsNullOrEmpty(acctPrefix)) cfg.AccountPrefix = (acctPrefix == "1");
                        cfg.AccountSuffix = acctSuffix ?? "";
                        if (!string.IsNullOrEmpty(regMode)) cfg.RegisterMode = regMode;
                        if (!string.IsNullOrEmpty(acLogout)) cfg.AcLogout = acLogout;
                    }
                }
            }
            catch
            {
            }

            return cfg;
        }

        private static string BuildPortalApiUrl(string endpoint, List<KeyValuePair<string, string>> data, PortalConfig cfg, string clientIp)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("http://").Append(PortalHost).Append(":").Append(cfg.EpHttpPort).Append("/eportal/portal/").Append(endpoint).Append("?");

            int xorKey = 0;
            if (cfg.PageDataEncrypt)
            {
                string keySeed = (cfg.EncryptionType == 1) ? cfg.SecretKey : (clientIp ?? "");
                xorKey = ComputeXorKey(keySeed);
            }

            for (int i = 0; i < data.Count; i++)
            {
                if (i > 0) sb.Append('&');
                string k = data[i].Key;
                string v = data[i].Value ?? "";
                if (cfg.PageDataEncrypt)
                {
                    v = XorHexEncode(v, xorKey);
                }
                sb.Append(Uri.EscapeDataString(k)).Append('=').Append(Uri.EscapeDataString(v));
            }

            if (cfg.PageDataEncrypt)
            {
                sb.Append("&encrypt=1");
            }
            sb.Append("&v=").Append(NextRandom());
            sb.Append("&lang=zh");
            return sb.ToString();
        }

        private static string DirectGetText(string url, int timeoutMs, out int statusCode)
        {
            statusCode = 0;
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Proxy = null;
            req.AllowAutoRedirect = false;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.KeepAlive = false;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) CampusWifi/2.0";

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                statusCode = (int)resp.StatusCode;
                using (Stream stream = resp.GetResponseStream())
                {
                    if (stream == null) return "";
                    using (MemoryStream ms = new MemoryStream())
                    {
                        stream.CopyTo(ms);
                        byte[] bytes = ms.ToArray();
                        try
                        {
                            return Utf8Strict.GetString(bytes);
                        }
                        catch
                        {
                            return Gbk.GetString(bytes);
                        }
                    }
                }
            }
        }

        public static bool TestInternetOnline()
        {
            for (int i = 0; i < ProbeHosts.Length; i++)
            {
                string host = ProbeHosts[i];
                try
                {
                    IPAddress[] addrs = Dns.GetHostAddresses(host);
                    IPAddress ipv4 = null;
                    for (int j = 0; j < addrs.Length; j++)
                    {
                        if (addrs[j].AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        {
                            ipv4 = addrs[j];
                            break;
                        }
                    }
                    if (ipv4 == null) continue;

                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://" + ipv4.ToString() + "/");
                    req.Host = host;
                    req.Method = "GET";
                    req.Proxy = null;
                    req.AllowAutoRedirect = false;
                    req.Timeout = 3500;
                    req.ReadWriteTimeout = 3500;
                    req.KeepAlive = false;
                    req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) CampusNetwork/2.0";

                    HttpWebResponse resp = null;
                    try
                    {
                        resp = (HttpWebResponse)req.GetResponse();
                    }
                    catch (WebException ex)
                    {
                        resp = ex.Response as HttpWebResponse;
                    }

                    if (resp != null)
                    {
                        try
                        {
                            int code = (int)resp.StatusCode;
                            string loc = resp.Headers["Location"] ?? "";
                            if ((code == 301 || code == 302) &&
                                loc.StartsWith("https://" + host, StringComparison.OrdinalIgnoreCase))
                            {
                                return true;
                            }
                        }
                        finally
                        {
                            try { resp.Close(); } catch { }
                        }
                    }
                }
                catch
                {
                }
            }
            return false;
        }

        public static PortalSession GetSession()
        {
            PortalSession session = new PortalSession();
            session.ClientMac = "000000000000";

            try
            {
                int code;
                string url = PortalBase + "/drcom/chkstatus?callback=dr1001&v=" + NextRandom();
                string body = DirectGetText(url, 4000, out code);
                if (code == 200)
                {
                    Match m = Regex.Match(body, @"dr1001\s*\(\s*(\{.*\})\s*\)", RegexOptions.Singleline);
                    if (m.Success)
                    {
                        string json = m.Groups[1].Value;
                        string ip = JsonValue(json, "v46ip");
                        if (string.IsNullOrEmpty(ip)) ip = JsonValue(json, "ss5");
                        string mac = JsonValue(json, "ss4").Replace(":", "").Replace("-", "");
                        string res = JsonValue(json, "result");

                        IPAddress parsed;
                        if (IPAddress.TryParse(ip, out parsed) &&
                            parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                            !parsed.Equals(IPAddress.Any))
                        {
                            session.Reachable = true;
                            session.PortalOnline = (res == "1");
                            session.ClientIp = ip;
                            session.ClientMac = Regex.IsMatch(mac, "^[a-fA-F0-9]{12}$") ? mac : "000000000000";
                            return session;
                        }
                    }
                }
            }
            catch
            {
            }

            // Fallback: parse v46ip from portal homepage
            try
            {
                int code;
                string html = DirectGetText(PortalBase + "/", 4000, out code);
                if (code == 200)
                {
                    Match ipMatch = Regex.Match(html, @"v46ip='([^']+)'");
                    if (!ipMatch.Success) ipMatch = Regex.Match(html, @"ss5=""([^""]+)""");
                    if (ipMatch.Success)
                    {
                        string ip = ipMatch.Groups[1].Value.Trim();
                        IPAddress parsed;
                        if (IPAddress.TryParse(ip, out parsed) &&
                            parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                            !parsed.Equals(IPAddress.Any))
                        {
                            session.Reachable = true;
                            session.ClientIp = ip;
                            Match macMatch = Regex.Match(html, @"ss4=""([^""]+)""");
                            if (macMatch.Success)
                            {
                                string mac = macMatch.Groups[1].Value.Trim().Replace(":", "").Replace("-", "");
                                if (Regex.IsMatch(mac, "^[a-fA-F0-9]{12}$")) session.ClientMac = mac;
                            }
                            return session;
                        }
                    }
                }
            }
            catch
            {
            }

            session.Reachable = false;
            session.Error = "无法连接校园网认证页 (" + PortalHost + ")，请检查网线是否插好。";
            return session;
        }

        public static LoginResult Login(SavedCredential cred, PortalSession session)
        {
            if (session == null || !session.Reachable || string.IsNullOrEmpty(session.ClientIp))
            {
                return new LoginResult
                {
                    Accepted = false,
                    Code = "unreachable",
                    Message = "无法连接到校园网认证服务器 (" + PortalHost + ")。"
                };
            }

            PortalConfig cfg = FetchPortalConfig(session.ClientIp);
            string account = cred.Username ?? "";
            if (cfg.AccountPrefix)
            {
                account = ",0," + account;
            }
            if (!string.IsNullOrEmpty(cfg.AccountSuffix) && !account.EndsWith(cfg.AccountSuffix, StringComparison.OrdinalIgnoreCase))
            {
                account = account + cfg.AccountSuffix;
            }
            string password = cred.Password ?? "";

            string sendAccount = cfg.NoFilterAccAndPwd ? ToBase64Utf8(account) : account;
            string sendPassword = cfg.NoFilterAccAndPwd ? ToBase64Utf8(password) : password;

            List<KeyValuePair<string, string>> data = new List<KeyValuePair<string, string>>();
            data.Add(new KeyValuePair<string, string>("callback", "dr1003"));
            data.Add(new KeyValuePair<string, string>("login_method", cfg.LoginMethod));
            data.Add(new KeyValuePair<string, string>("is_base64encode", cfg.NoFilterAccAndPwd ? "1" : "0"));
            data.Add(new KeyValuePair<string, string>("user_account", sendAccount));
            data.Add(new KeyValuePair<string, string>("user_password", sendPassword));
            data.Add(new KeyValuePair<string, string>("wlan_user_ip", session.ClientIp));
            data.Add(new KeyValuePair<string, string>("wlan_user_ipv6", ""));
            data.Add(new KeyValuePair<string, string>("wlan_user_mac", session.ClientMac ?? "000000000000"));
            data.Add(new KeyValuePair<string, string>("wlan_vlan_id", "0"));
            data.Add(new KeyValuePair<string, string>("wlan_ac_ip", ""));
            data.Add(new KeyValuePair<string, string>("wlan_ac_name", ""));
            data.Add(new KeyValuePair<string, string>("authex_enable", ""));
            data.Add(new KeyValuePair<string, string>("terminal_type", "1"));
            data.Add(new KeyValuePair<string, string>("lang", "zh"));
            data.Add(new KeyValuePair<string, string>("jsVersion", JsVersion));
            data.Add(new KeyValuePair<string, string>("program_index", cfg.ProgramIndex));
            data.Add(new KeyValuePair<string, string>("page_index", cfg.PageIndex));

            string loginUrl = BuildPortalApiUrl("login", data, cfg, session.ClientIp);

            try
            {
                int statusCode = 0;
                string body = "";
                try
                {
                    body = DirectGetText(loginUrl, 6000, out statusCode);
                }
                catch (WebException wex)
                {
                    HttpWebResponse errResp = wex.Response as HttpWebResponse;
                    if (errResp != null)
                    {
                        statusCode = (int)errResp.StatusCode;
                        try { errResp.Close(); } catch { }
                    }
                    // 仅当新版接口不可用时兜底尝试旧版 801 接口
                    if (statusCode == 0 || statusCode == 404)
                    {
                        string legacyUrl = LegacyLoginBase +
                            "&callback=dr1003&login_method=1" +
                            "&user_account=" + Uri.EscapeDataString(account) +
                            "&user_password=" + Uri.EscapeDataString(password) +
                            "&wlan_user_ip=" + Uri.EscapeDataString(session.ClientIp) +
                            "&wlan_user_ipv6=&wlan_user_mac=" + Uri.EscapeDataString(session.ClientMac ?? "000000000000") +
                            "&wlan_ac_ip=&wlan_ac_name=&jsVersion=3.3.2&v=" + NextRandom();
                        body = DirectGetText(legacyUrl, 6000, out statusCode);
                    }
                }

                if (statusCode != 200)
                {
                    return new LoginResult
                    {
                        Accepted = false,
                        Code = "http_" + statusCode,
                        Message = "认证接口返回异常状态 (HTTP " + statusCode + ")。"
                    };
                }

                Match m = Regex.Match(body, @"dr1003\s*\(\s*(\{.*\})\s*\)", RegexOptions.Singleline);
                if (!m.Success)
                {
                    return new LoginResult
                    {
                        Accepted = false,
                        Code = "parse",
                        Message = "认证服务器返回格式异常。"
                    };
                }

                string json = m.Groups[1].Value;
                string resultStr = JsonValue(json, "result");
                string retCode = JsonValue(json, "ret_code");
                string rawMsg = JsonValue(json, "msg");
                string errcode = JsonValue(json, "errcode");

                if (resultStr == "1" || string.Equals(resultStr, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    return new LoginResult
                    {
                        Accepted = true,
                        Code = "0",
                        Message = "校园网登录成功 (IP: " + session.ClientIp + ")。"
                    };
                }

                if (retCode == "2")
                {
                    return new LoginResult
                    {
                        Accepted = false,
                        AlreadyOnline = true,
                        Code = "2",
                        Message = "当前 IP (" + session.ClientIp + ") 已在线。"
                    };
                }

                string detail = DecodePortalMessage(rawMsg);
                if (string.IsNullOrEmpty(detail)) detail = errcode;

                string hint;
                switch (retCode)
                {
                    case "1": hint = "账号或密码错误，或账号状态异常"; break;
                    case "3": hint = "校园网认证系统繁忙"; break;
                    case "5": hint = "Portal Challenge 失败"; break;
                    case "6": hint = "Portal Challenge 超时"; break;
                    case "7": hint = "RADIUS 认证被拒绝"; break;
                    case "8": hint = "RADIUS 认证超时"; break;
                    case "998": hint = "认证参数不完整"; break;
                    default: hint = "认证被拒绝 (代码 " + (string.IsNullOrEmpty(retCode) ? "未知" : retCode) + ")"; break;
                }

                if (!string.IsNullOrEmpty(detail))
                {
                    hint = hint + "（" + detail + "）";
                }

                return new LoginResult
                {
                    Accepted = false,
                    IsAuthError = (retCode == "1"),
                    Code = retCode,
                    Message = hint
                };
            }
            catch
            {
                return new LoginResult
                {
                    Accepted = false,
                    Code = "network",
                    Message = "请求认证接口失败，请检查有线网络连接。"
                };
            }
        }

        private static string JsonValue(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return "";
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(?:\"([^\"]*)\"|([^,}\\s]+))");
            if (!m.Success) return "";
            string val = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (val == "null") return "";
            return val.Trim();
        }

        private static bool JsonBool(string json, string key)
        {
            return string.Equals(JsonValue(json, key), "true", StringComparison.OrdinalIgnoreCase);
        }

        private static string DecodePortalMessage(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            string trimmed = input.Trim();
            // 新版 ePortal v4.5.2 直接返回明文 UTF-8 中文消息；仅当看起来是纯 Base64 字符串时尝试解码
            bool hasNonAscii = false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (trimmed[i] > 127) { hasNonAscii = true; break; }
            }
            if (!hasNonAscii && (trimmed.Length % 4) == 0 && Regex.IsMatch(trimmed, @"^[A-Za-z0-9+/]+={0,2}$"))
            {
                try
                {
                    byte[] raw = Convert.FromBase64String(trimmed);
                    string decoded;
                    try { decoded = Utf8Strict.GetString(raw).Trim(); }
                    catch { decoded = Gbk.GetString(raw).Trim(); }
                    if (!string.IsNullOrEmpty(decoded)) return decoded;
                }
                catch
                {
                }
            }
            return trimmed;
        }

        private static string ComputeMd5Hex(string text)
        {
            using (MD5 md5 = MD5.Create())
            {
                byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        private static string CookieHttpRequest(string url, string method, string postBody, CookieContainer cookies, int timeoutMs, out string finalUrl)
        {
            finalUrl = url;
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Proxy = null;
            req.AllowAutoRedirect = true;
            req.CookieContainer = cookies;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.KeepAlive = false;
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) CampusWifi/2.0";

            if (method == "POST" && postBody != null)
            {
                req.ContentType = "application/x-www-form-urlencoded";
                byte[] data = Encoding.UTF8.GetBytes(postBody);
                req.ContentLength = data.Length;
                using (Stream reqStream = req.GetRequestStream())
                {
                    reqStream.Write(data, 0, data.Length);
                }
            }

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                if (resp.ResponseUri != null) finalUrl = resp.ResponseUri.AbsoluteUri;
                using (Stream stream = resp.GetResponseStream())
                {
                    if (stream == null) return "";
                    using (StreamReader sr = new StreamReader(stream, Encoding.UTF8))
                    {
                        return sr.ReadToEnd();
                    }
                }
            }
        }

        public static LogoutResult LogoutThisDevice(SavedCredential cred, PortalSession session)
        {
            string targetIp = (session != null && session.Reachable) ? session.ClientIp : "";
            List<string> kickedSessions = new List<string>();
            bool selfLoginOk = false;
            string selfError = "";

            // 1. 优先通过安大校园网自助服务系统 (172.16.254.19:8080/Self) 执行真实 RADIUS 强制下线
            if (cred != null)
            {
                try
                {
                    CookieContainer cookies = new CookieContainer();
                    string finalUrl;
                    string loginHtml = CookieHttpRequest(SelfBase + "/login/", "GET", null, cookies, 5000, out finalUrl);

                    string checkcode = "";
                    Match ccMatch = Regex.Match(loginHtml, @"name=""checkcode""\s+value=""([^""]+)""");
                    if (ccMatch.Success) checkcode = ccMatch.Groups[1].Value;

                    // 初始化 Session randomCode
                    try
                    {
                        string dummyUrl;
                        CookieHttpRequest(SelfBase + "/login/randomCode?t=" + NextRandom(), "GET", null, cookies, 4000, out dummyUrl);
                    }
                    catch
                    {
                    }

                    string md5Pass = ComputeMd5Hex(cred.Password);
                    string postBody =
                        "foo=&bar=" +
                        "&checkcode=" + Uri.EscapeDataString(checkcode) +
                        "&account=" + Uri.EscapeDataString(cred.Username) +
                        "&password=" + Uri.EscapeDataString(md5Pass) +
                        "&code=";

                    string dashHtml = CookieHttpRequest(SelfBase + "/login/verify", "POST", postBody, cookies, 6000, out finalUrl);
                    if (finalUrl.IndexOf("/dashboard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        dashHtml.IndexOf("getOnlineList", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        selfLoginOk = true;
                        string listUrl;
                        string listJson = CookieHttpRequest(SelfBase + "/dashboard/getOnlineList", "GET", null, cookies, 5000, out listUrl);
                        MatchCollection items = Regex.Matches(listJson ?? "", @"\{[^{}]+\}");
                        for (int i = 0; i < items.Count; i++)
                        {
                            string item = items[i].Value;
                            string itemIp = JsonValue(item, "ip");
                            string sessionId = JsonValue(item, "sessionId");
                            if (!string.IsNullOrEmpty(targetIp) &&
                                string.Equals(itemIp, targetIp, StringComparison.OrdinalIgnoreCase) &&
                                !string.IsNullOrEmpty(sessionId))
                            {
                                string offUrl;
                                string offResp = CookieHttpRequest(
                                    SelfBase + "/dashboard/tooffline?sessionid=" + Uri.EscapeDataString(sessionId),
                                    "GET", null, cookies, 6000, out offUrl);
                                if (JsonBool(offResp, "success"))
                                {
                                    kickedSessions.Add(sessionId);
                                }
                            }
                        }
                    }
                    else
                    {
                        selfError = "自助服务平台登录失败（请确认账号密码正确）。";
                    }
                }
                catch
                {
                    selfError = "连接自助服务平台 (172.16.254.19:8080) 失败。";
                }
            }

            // 2. 补充调用新版 ePortal 注销接口（ac_logout=1/0）
            if (!string.IsNullOrEmpty(targetIp))
            {
                PortalConfig cfg = FetchPortalConfig(targetIp);
                string realMac = (session != null && !string.IsNullOrEmpty(session.ClientMac)) ? session.ClientMac : "000000000000";
                string acct = (cred != null && !string.IsNullOrEmpty(cred.Username)) ? cred.Username : "drcom";
                string pwd = (cred != null && !string.IsNullOrEmpty(cred.Password)) ? cred.Password : "123";

                int[] modes = new int[] { 1, 0 };
                for (int i = 0; i < modes.Length; i++)
                {
                    try
                    {
                        List<KeyValuePair<string, string>> data = new List<KeyValuePair<string, string>>();
                        data.Add(new KeyValuePair<string, string>("callback", "dr1006"));
                        data.Add(new KeyValuePair<string, string>("login_method", cfg.LoginMethod));
                        data.Add(new KeyValuePair<string, string>("user_account", acct));
                        data.Add(new KeyValuePair<string, string>("user_password", pwd));
                        data.Add(new KeyValuePair<string, string>("ac_logout", modes[i].ToString()));
                        data.Add(new KeyValuePair<string, string>("register_mode", cfg.RegisterMode));
                        data.Add(new KeyValuePair<string, string>("wlan_user_ip", targetIp));
                        data.Add(new KeyValuePair<string, string>("wlan_user_ipv6", ""));
                        data.Add(new KeyValuePair<string, string>("wlan_vlan_id", "0"));
                        data.Add(new KeyValuePair<string, string>("wlan_user_mac", realMac));
                        data.Add(new KeyValuePair<string, string>("wlan_ac_ip", ""));
                        data.Add(new KeyValuePair<string, string>("wlan_ac_name", ""));
                        data.Add(new KeyValuePair<string, string>("jsVersion", JsVersion));
                        data.Add(new KeyValuePair<string, string>("program_index", cfg.ProgramIndex));
                        data.Add(new KeyValuePair<string, string>("page_index", cfg.PageIndex));

                        string url = BuildPortalApiUrl("logout", data, cfg, targetIp);
                        int statusCode;
                        DirectGetText(url, 4000, out statusCode);
                    }
                    catch
                    {
                    }
                }
            }

            // 3. 等待链路同步并实测验证是否已真正断开外网
            Thread.Sleep(1500);
            bool stillOnline = TestInternetOnline();

            if (!stillOnline)
            {
                if (kickedSessions.Count > 0)
                {
                    return new LogoutResult
                    {
                        Success = true,
                        Message = "本机已成功注销下线（IP: " + targetIp + "，会话 " + string.Join(",", kickedSessions.ToArray()) + "）。"
                    };
                }
                if (selfLoginOk)
                {
                    return new LogoutResult
                    {
                        Success = true,
                        AlreadyOffline = true,
                        Message = "本机当前已处于离线状态（IP: " + (string.IsNullOrEmpty(targetIp) ? "未知" : targetIp) + "）。"
                    };
                }
                return new LogoutResult
                {
                    Success = true,
                    Message = "本机已注销下线，外网连接已断开。"
                };
            }

            if (kickedSessions.Count > 0)
            {
                return new LogoutResult
                {
                    Success = false,
                    Message = "已向校园网发送强制下线指令（会话 " + string.Join(",", kickedSessions.ToArray()) + "），但外网似乎尚未断开，请稍后再检测。"
                };
            }

            if (!string.IsNullOrEmpty(selfError))
            {
                return new LogoutResult
                {
                    Success = false,
                    Message = "注销失败：" + selfError
                };
            }

            return new LogoutResult
            {
                Success = false,
                Message = "未在自助服务在线设备列表中找到本机 IP（" + (string.IsNullOrEmpty(targetIp) ? "未知" : targetIp) + "），本机可能未通过当前账号认证。"
            };
        }
    }

    internal static class TrayIconFactory
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr hwndInsertAfter, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        public static void HideTitleBarIcon(Window window)
        {
            const int GWL_EXSTYLE = -20;
            const int WS_EX_DLGMODALFRAME = 0x0001;
            const uint SWP_NOSIZE = 0x0001;
            const uint SWP_NOMOVE = 0x0002;
            const uint SWP_NOZORDER = 0x0004;
            const uint SWP_FRAMECHANGED = 0x0020;
            const uint WM_SETICON = 0x0080;

            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_DLGMODALFRAME);
            SendMessage(hwnd, WM_SETICON, IntPtr.Zero, IntPtr.Zero);
            SendMessage(hwnd, WM_SETICON, new IntPtr(1), IntPtr.Zero);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
        }

        public static Icon CreateTrayIcon(bool monitoring, bool isError)
        {
            System.Drawing.Color c1;
            System.Drawing.Color c2;
            if (isError && monitoring)
            {
                c1 = System.Drawing.Color.FromArgb(255, 220, 38, 38);
                c2 = System.Drawing.Color.FromArgb(255, 239, 68, 68);
            }
            else if (monitoring)
            {
                // 开启后台守护：蓝色图标
                c1 = System.Drawing.Color.FromArgb(255, 37, 99, 235);
                c2 = System.Drawing.Color.FromArgb(255, 14, 165, 233);
            }
            else
            {
                // 未开启后台守护：灰色图标
                c1 = System.Drawing.Color.FromArgb(255, 100, 116, 139);
                c2 = System.Drawing.Color.FromArgb(255, 148, 163, 184);
            }

            const int size = 32;
            using (Bitmap bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);

                using (GraphicsPath path = new GraphicsPath())
                {
                    float pad = 2f;
                    float w = size - pad * 2f;
                    float r = 8f;
                    path.AddArc(pad, pad, r * 2, r * 2, 180, 90);
                    path.AddArc(pad + w - r * 2, pad, r * 2, r * 2, 270, 90);
                    path.AddArc(pad + w - r * 2, pad + w - r * 2, r * 2, r * 2, 0, 90);
                    path.AddArc(pad, pad + w - r * 2, r * 2, r * 2, 90, 90);
                    path.CloseFigure();

                    using (System.Drawing.Drawing2D.LinearGradientBrush brush = new System.Drawing.Drawing2D.LinearGradientBrush(new PointF(0, 0), new PointF(size, size), c1, c2))
                    {
                        g.FillPath(brush, path);
                    }
                }

                using (System.Drawing.Pen pen = new System.Drawing.Pen(System.Drawing.Color.White, 2.7f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawArc(pen, 5f, 9f, 22f, 22f, 222, 96);
                    g.DrawArc(pen, 9.5f, 13.5f, 13f, 13f, 222, 96);
                }

                g.FillEllipse(System.Drawing.Brushes.White, 13.8f, 20.5f, 4.4f, 4.4f);

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

        public static void TrimMemory()
        {
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
                SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
            }
            catch
            {
            }
        }
    }

    internal sealed class MainWindowController
    {
        private readonly Window _window;
        private readonly bool _startInTray;

        // UI controls
        private readonly Border _headerLogo;
        private readonly DropShadowEffect _headerLogoGlow;
        private readonly Border _statusCard;
        private readonly DropShadowEffect _statusCardGlow;
        private readonly Canvas _particleCanvas;
        private readonly DropShadowEffect _particleCanvasGlow;
        private readonly Border _statusPulseRing;
        private readonly ScaleTransform _statusPulseScale;
        private readonly Border _statusHalo;
        private readonly System.Windows.Shapes.Ellipse _statusDot;
        private readonly DropShadowEffect _statusDotGlow;
        private readonly Border _guardPill;
        private readonly TextBlock _guardPillText;
        private readonly TextBlock _statusTitle;
        private readonly TextBlock _statusSub;
        private readonly TextBlock _statusMeta;
        private readonly Button _btnToggleMonitor;
        private readonly Button _btnCheckNow;
        private readonly Button _btnLogout;
        private readonly CheckBox _chkAutostart;
        private readonly TextBlock _lblAutostartState;

        private readonly Border _credBadge;
        private readonly TextBlock _credBadgeText;
        private readonly TextBox _txtUsername;
        private readonly PasswordBox _pwdBox;
        private readonly TextBox _txtPasswordVisible;
        private readonly CheckBox _chkShowPwd;
        private readonly ComboBox _cmbInterval;
        private readonly Button _btnSaveCred;
        private readonly TextBlock _lblSaveHint;

        private readonly ScrollViewer _logScroll;
        private readonly StackPanel _logPanel;
        private readonly Button _btnAbout;
        private readonly Button _btnCheckUpdate;
        private readonly System.Windows.Shapes.Ellipse _updateDot;
        private readonly Border _updateBanner;
        private readonly Border _updateBannerBadge;
        private readonly TextBlock _updateBannerBadgeText;
        private readonly TextBlock _updateBannerText;
        private readonly Button _btnBannerUpdate;
        private readonly Button _btnBannerDismiss;
        private readonly Popup _aboutPopup;
        private readonly TextBlock _txtGithubLink;
        private readonly TextBlock _txtHomeLink;
        private readonly Button _btnCopyWechat;
        private DateTime _aboutPopupClosedAt = DateTime.MinValue;
        private readonly TextBlock _lblFooterHint;
        private readonly Button _btnOpenLog;
        private readonly Button _btnClearLog;
        private readonly Button _btnExit;

        // Tray
        private readonly WinForms.NotifyIcon _trayIcon;
        private readonly WinForms.ToolStripMenuItem _trayStatusItem;
        private readonly WinForms.ToolStripMenuItem _trayToggleItem;
        private readonly WinForms.ToolStripMenuItem _trayAutostartItem;
        private Icon _currentTrayIcon;
        private string _lastTrayKey = "";
        private bool _glowAnimating;

        // Cached frozen brushes (zero GC churn)
        private static readonly Dictionary<string, SolidColorBrush> BrushCache = new Dictionary<string, SolidColorBrush>();
        private static readonly Dictionary<string, System.Windows.Media.LinearGradientBrush> GradCache = new Dictionary<string, System.Windows.Media.LinearGradientBrush>();
        private static readonly System.Windows.Media.FontFamily MonoFont = new System.Windows.Media.FontFamily("Consolas, Microsoft YaHei UI");
        private static readonly System.Windows.Media.FontFamily UiFont = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");

        // Orbiting blue border particles
        private sealed class OrbitParticle
        {
            public System.Windows.Shapes.Ellipse Visual;
            public double BasePhase;
            public double SpeedFactor;
            public double DriftPhase;
            public double DriftAmp;
            public double TwinkleSpeed;
            public double Size;
            public double BaseOpacity;
        }
        private readonly List<OrbitParticle> _particles = new List<OrbitParticle>();
        private readonly Stopwatch _particleClock = new Stopwatch();
        private bool _particleRenderingHooked;
        private bool _particleActive;

        // State
        private CancellationTokenSource _monitorCts;
        private AutoResetEvent _wakeSignal = new AutoResetEvent(false);
        private bool _isMonitoring;
        private bool _isBusyCheck;
        private bool _isBusyLogout;
        private bool _isBusyUpdate;
        private bool _isExiting;
        private UpdateCheckResult _availableUpdate;
        private bool _updateBannerDismissed;
        private string _notifiedUpdateTag = "";
        private DateTime _lastUpdateCheckUtc = DateTime.MinValue;
        private int _silentUpdateCheckRunning;
        private bool _urgentPromptOpen;
        private System.Threading.Timer _periodicUpdateTimer;
        private bool _suppressAutostartEvent;
        private bool _suppressPwdSync;
        private bool _hasSavedPasswordPlaceholder;
        private bool _credentialsUpdated;
        private string _savedPasswordCache;
        private string _lastKnownIp = "";
        private VisualState _lastNetworkState = VisualState.Stopped;
        private string _lastStatusTitle = "网络检测中";
        private string _lastStatusSub = "正在检测当前网络状态...";
        private DateTime _lastCheckTime = DateTime.MinValue;
        private string _lastVisualSig = "";
        private string _lastGlowHex = "#2563EB";
        private volatile bool _isWindowVisibleCached;

        private const string WindowXaml =
@"<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Title=''
        Width='556' SizeToContent='Height' MinWidth='540'
        WindowStartupLocation='CenterScreen'
        ResizeMode='CanMinimize'
        Background='#F3F6FB'
        FontFamily='Microsoft YaHei UI, Segoe UI'
        TextOptions.TextFormattingMode='Display'
        UseLayoutRounding='True'>
  <Window.Resources>
    <Style x:Key='PrimaryButton' TargetType='Button'>
      <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='Background' Value='#2563EB'/>
      <Setter Property='Foreground' Value='White'/>
      <Setter Property='FontWeight' Value='SemiBold'/>
      <Setter Property='FontSize' Value='13'/>
      <Setter Property='Padding' Value='16,9'/>
      <Setter Property='BorderThickness' Value='0'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' Background='{TemplateBinding Background}' CornerRadius='8' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#1D4ED8'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#1E40AF'/>
              </Trigger>
              <Trigger Property='IsEnabled' Value='False'>
                <Setter TargetName='bd' Property='Opacity' Value='0.55'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='DangerButton' TargetType='Button'>
      <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='Background' Value='#FEF2F2'/>
      <Setter Property='Foreground' Value='#DC2626'/>
      <Setter Property='BorderBrush' Value='#FECACA'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='FontWeight' Value='SemiBold'/>
      <Setter Property='FontSize' Value='13'/>
      <Setter Property='Padding' Value='16,9'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='8' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#FEE2E2'/>
              </Trigger>
              <Trigger Property='IsEnabled' Value='False'>
                <Setter TargetName='bd' Property='Opacity' Value='0.55'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='SecondaryButton' TargetType='Button'>
      <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='Background' Value='#F8FAFC'/>
      <Setter Property='Foreground' Value='#334155'/>
      <Setter Property='BorderBrush' Value='#CBD5E1'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='FontSize' Value='12.5'/>
      <Setter Property='Padding' Value='12,6'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='7' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#EEF2F6'/>
              </Trigger>
              <Trigger Property='IsEnabled' Value='False'>
                <Setter TargetName='bd' Property='Opacity' Value='0.55'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='LinkButton' TargetType='Button'>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='Foreground' Value='#2563EB'/>
      <Setter Property='BorderThickness' Value='0'/>
      <Setter Property='FontSize' Value='12'/>
      <Setter Property='Padding' Value='4,2'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <TextBlock x:Name='tb' Text='{TemplateBinding Content}' Foreground='{TemplateBinding Foreground}'/>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='tb' Property='TextDecorations' Value='Underline'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='ExitPillButton' TargetType='Button'>
      <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='Background' Value='#FFFFFF'/>
      <Setter Property='Foreground' Value='#475569'/>
      <Setter Property='BorderBrush' Value='#DCE3EE'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='FontSize' Value='12'/>
      <Setter Property='FontWeight' Value='Medium'/>
      <Setter Property='Padding' Value='11,5'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='14' Padding='{TemplateBinding Padding}'>
              <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
                <Canvas Width='12' Height='12' Margin='0,0,5,0' VerticalAlignment='Center'>
                  <Path x:Name='icArc' Data='M 3.2,2.8 A 4.6,4.6 0 1 0 8.8,2.8' Stroke='#64748B' StrokeThickness='1.4' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>
                  <Line x:Name='icLine' X1='6' Y1='1.2' X2='6' Y2='5.8' Stroke='#64748B' StrokeThickness='1.4' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>
                </Canvas>
                <ContentPresenter VerticalAlignment='Center'/>
              </StackPanel>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#FEF2F2'/>
                <Setter TargetName='bd' Property='BorderBrush' Value='#FCA5A5'/>
                <Setter Property='Foreground' Value='#DC2626'/>
                <Setter TargetName='icArc' Property='Stroke' Value='#DC2626'/>
                <Setter TargetName='icLine' Property='Stroke' Value='#DC2626'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#FEE2E2'/>
                <Setter TargetName='bd' Property='BorderBrush' Value='#F87171'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='InfoIconButton' TargetType='Button'>
      <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='Width' Value='28'/>
      <Setter Property='Height' Value='28'/>
      <Setter Property='Background' Value='#FFFFFF'/>
      <Setter Property='BorderBrush' Value='#DCE3EE'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='ToolTip' Value='开发者信息'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' Width='28' Height='28' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='14'>
              <Canvas Width='14' Height='14' HorizontalAlignment='Center' VerticalAlignment='Center'>
                <Ellipse x:Name='icRing' Width='12.5' Height='12.5' Canvas.Left='0.75' Canvas.Top='0.75' Stroke='#64748B' StrokeThickness='1.35'/>
                <Ellipse x:Name='icDot' Width='2' Height='2' Canvas.Left='6' Canvas.Top='3.3' Fill='#64748B'/>
                <Line x:Name='icStem' X1='7' Y1='6.5' X2='7' Y2='10.3' Stroke='#64748B' StrokeThickness='1.5' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>
              </Canvas>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#EFF6FF'/>
                <Setter TargetName='bd' Property='BorderBrush' Value='#93C5FD'/>
                <Setter TargetName='icRing' Property='Stroke' Value='#2563EB'/>
                <Setter TargetName='icDot' Property='Fill' Value='#2563EB'/>
                <Setter TargetName='icStem' Property='Stroke' Value='#2563EB'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#DBEAFE'/>
                <Setter TargetName='bd' Property='BorderBrush' Value='#60A5FA'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='UpdateIconButton' TargetType='Button'>
      <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='Width' Value='28'/>
      <Setter Property='Height' Value='28'/>
      <Setter Property='Background' Value='#FFFFFF'/>
      <Setter Property='BorderBrush' Value='#DCE3EE'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='ToolTip' Value='检查更新 (v1.1.2)'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' Width='28' Height='28' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='14'>
              <Canvas Width='14' Height='14' HorizontalAlignment='Center' VerticalAlignment='Center'>
                <Path x:Name='icArc' Data='M 11.4,6.4 A 4.6,4.6 0 1 1 10.2,3.4' Stroke='#64748B' StrokeThickness='1.35' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>
                <Path x:Name='icArrow' Data='M 10.7,1.6 L 10.6,4.2 L 8.0,4.0' Stroke='#64748B' StrokeThickness='1.35' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'/>
              </Canvas>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#EFF6FF'/>
                <Setter TargetName='bd' Property='BorderBrush' Value='#93C5FD'/>
                <Setter TargetName='icArc' Property='Stroke' Value='#2563EB'/>
                <Setter TargetName='icArrow' Property='Stroke' Value='#2563EB'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#DBEAFE'/>
                <Setter TargetName='bd' Property='BorderBrush' Value='#60A5FA'/>
              </Trigger>
              <Trigger Property='IsEnabled' Value='False'>
                <Setter TargetName='bd' Property='Opacity' Value='0.55'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='ToggleSwitch' TargetType='CheckBox'>
      <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='CheckBox'>
            <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
              <Border x:Name='track' Width='40' Height='22' CornerRadius='11' Background='#CBD5E1' Padding='2'>
                <Ellipse x:Name='thumb' Width='18' Height='18' Fill='White' HorizontalAlignment='Left'/>
              </Border>
              <ContentPresenter Margin='8,0,0,0' VerticalAlignment='Center'/>
            </StackPanel>
            <ControlTemplate.Triggers>
              <Trigger Property='IsChecked' Value='True'>
                <Setter TargetName='track' Property='Background' Value='#2563EB'/>
                <Setter TargetName='thumb' Property='HorizontalAlignment' Value='Right'/>
              </Trigger>
              <Trigger Property='IsEnabled' Value='False'>
                <Setter TargetName='track' Property='Opacity' Value='0.5'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='ModernTextBox' TargetType='TextBox'>
      <Setter Property='Height' Value='34'/>
      <Setter Property='Padding' Value='10,6'/>
      <Setter Property='FontSize' Value='13'/>
      <Setter Property='VerticalContentAlignment' Value='Center'/>
      <Setter Property='Background' Value='#FFFFFF'/>
      <Setter Property='BorderBrush' Value='#CBD5E1'/>
      <Setter Property='BorderThickness' Value='1'/>
    </Style>

    <Style x:Key='ModernPasswordBox' TargetType='PasswordBox'>
      <Setter Property='Height' Value='34'/>
      <Setter Property='Padding' Value='10,6'/>
      <Setter Property='FontSize' Value='13'/>
      <Setter Property='VerticalContentAlignment' Value='Center'/>
      <Setter Property='Background' Value='#FFFFFF'/>
      <Setter Property='BorderBrush' Value='#CBD5E1'/>
      <Setter Property='BorderThickness' Value='1'/>
    </Style>
  </Window.Resources>

  <Grid Margin='18,16,18,14'>
    <Grid.RowDefinitions>
      <RowDefinition Height='Auto'/>
      <RowDefinition Height='Auto'/>
      <RowDefinition Height='Auto'/>
      <RowDefinition Height='Auto'/>
      <RowDefinition Height='Auto'/>
      <RowDefinition Height='Auto'/>
    </Grid.RowDefinitions>

    <!-- Header -->
    <DockPanel Grid.Row='0' Margin='2,0,2,14'>
      <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
        <Border x:Name='HeaderLogo' Width='38' Height='38' CornerRadius='11' Margin='0,0,12,0'>
          <Border.Background>
            <LinearGradientBrush StartPoint='0,0' EndPoint='1,1'>
              <GradientStop Color='#2563EB' Offset='0'/>
              <GradientStop Color='#0EA5E9' Offset='1'/>
            </LinearGradientBrush>
          </Border.Background>
          <Canvas Width='22' Height='22'>
            <Path Data='M 3,9.5 A 11,11 0 0 1 19,9.5' Stroke='White' StrokeThickness='2.1' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>
            <Path Data='M 6.2,13.2 A 6.6,6.6 0 0 1 15.8,13.2' Stroke='White' StrokeThickness='2.1' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>
            <Ellipse Width='3.6' Height='3.6' Fill='White' Canvas.Left='9.2' Canvas.Top='15.6'/>
          </Canvas>
        </Border>
        <StackPanel VerticalAlignment='Center'>
          <TextBlock Text='AHU校园网自动登录助手' FontSize='17' FontWeight='Bold' Foreground='#0F172A'/>
          <TextBlock Text='适配 172.16.253.3 · 断线自动重连 · 静默托盘运行' FontSize='11.5' Foreground='#64748B' Margin='0,2,0,0'/>
        </StackPanel>
      </StackPanel>
    </DockPanel>

    <!-- Status Hero Card + Real Gaussian Glow + Orbiting Starlight Particles -->
    <Grid Grid.Row='1' Margin='0,0,0,13'>
      <Border x:Name='StatusCard' Background='#FFFFFF' BorderBrush='#E2E8F0' BorderThickness='1' CornerRadius='14' Padding='16,15'>
        <StackPanel>
          <DockPanel LastChildFill='True'>
            <Button x:Name='BtnToggleMonitor' DockPanel.Dock='Right' Style='{StaticResource PrimaryButton}' Content='启动后台守护' VerticalAlignment='Center' Margin='12,0,0,0' MinWidth='114'/>
            <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
              <Grid Width='32' Height='32' Margin='0,0,11,0' VerticalAlignment='Center'>
                <Border x:Name='StatusPulseRing' Width='26' Height='26' CornerRadius='13' Background='#3B82F6' Opacity='0' RenderTransformOrigin='0.5,0.5'>
                  <Border.RenderTransform>
                    <ScaleTransform x:Name='StatusPulseScale' ScaleX='1' ScaleY='1'/>
                  </Border.RenderTransform>
                </Border>
                <Border x:Name='StatusHalo' Width='26' Height='26' CornerRadius='13' Background='#E2E8F0' HorizontalAlignment='Center' VerticalAlignment='Center'>
                  <Ellipse x:Name='StatusDot' Width='12' Height='12' Fill='#64748B' HorizontalAlignment='Center' VerticalAlignment='Center'/>
                </Border>
              </Grid>
              <StackPanel VerticalAlignment='Center'>
                <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
                  <TextBlock x:Name='StatusTitle' Text='后台守护未启动' FontSize='15.5' FontWeight='Bold' Foreground='#0F172A' VerticalAlignment='Center'/>
                  <Border x:Name='GuardPill' Background='#F1F5F9' CornerRadius='9' Padding='7,2' Margin='8,0,0,0' VerticalAlignment='Center'>
                    <TextBlock x:Name='GuardPillText' Text='未守护' FontSize='10.5' FontWeight='SemiBold' Foreground='#64748B'/>
                  </Border>
                </StackPanel>
                <TextBlock x:Name='StatusSub' Text='正在检测当前网络状态...' FontSize='12' Foreground='#475569' Margin='0,3,0,0' TextTrimming='CharacterEllipsis'/>
              </StackPanel>
            </StackPanel>
          </DockPanel>

          <TextBlock x:Name='StatusMeta' Text='上次检测：--' FontSize='11.5' Foreground='#94A3B8' Margin='43,4,0,12'/>

          <Border Height='1' Background='#F1F5F9' Margin='0,0,0,12'/>

          <DockPanel>
            <StackPanel DockPanel.Dock='Left' Orientation='Horizontal'>
              <Button x:Name='BtnCheckNow' Style='{StaticResource SecondaryButton}' Content='立即检测 / 登录' Margin='0,0,8,0'/>
              <Button x:Name='BtnLogout' Style='{StaticResource SecondaryButton}' Content='注销下线' Foreground='#DC2626' BorderBrush='#FECACA' Background='#FFF5F5'/>
            </StackPanel>
            <StackPanel DockPanel.Dock='Right' Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
              <TextBlock Text='开机自启' FontSize='12.5' Foreground='#334155' VerticalAlignment='Center' Margin='0,0,8,0'/>
              <CheckBox x:Name='ChkAutostart' Style='{StaticResource ToggleSwitch}' VerticalAlignment='Center'/>
              <TextBlock x:Name='LblAutostartState' Text='未开启' FontSize='12' Foreground='#64748B' VerticalAlignment='Center' Margin='2,0,0,0' MinWidth='40'/>
            </StackPanel>
          </DockPanel>
        </StackPanel>
      </Border>
      <Canvas x:Name='ParticleCanvas' IsHitTestVisible='False' ClipToBounds='False' Visibility='Collapsed'/>
    </Grid>

    <!-- Account Card -->
    <Border Grid.Row='2' Background='#FFFFFF' BorderBrush='#E2E8F0' BorderThickness='1' CornerRadius='12' Padding='16,14' Margin='0,0,0,12'>
      <StackPanel>
        <DockPanel Margin='0,0,0,12'>
          <TextBlock Text='校园网账号设置' FontSize='13.5' FontWeight='SemiBold' Foreground='#0F172A' VerticalAlignment='Center'/>
          <Border x:Name='CredBadge' DockPanel.Dock='Right' Background='#FEF3C7' CornerRadius='10' Padding='9,3' HorizontalAlignment='Right'>
            <TextBlock x:Name='CredBadgeText' Text='未配置' FontSize='11.5' FontWeight='SemiBold' Foreground='#B45309'/>
          </Border>
        </DockPanel>

        <Grid Margin='0,0,0,10'>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width='54'/>
            <ColumnDefinition Width='*'/>
          </Grid.ColumnDefinitions>
          <TextBlock Text='账号' FontSize='13' Foreground='#475569' VerticalAlignment='Center'/>
          <TextBox x:Name='TxtUsername' Grid.Column='1' Style='{StaticResource ModernTextBox}'/>
        </Grid>

        <Grid Margin='0,0,0,12'>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width='54'/>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='Auto'/>
          </Grid.ColumnDefinitions>
          <TextBlock Text='密码' FontSize='13' Foreground='#475569' VerticalAlignment='Center'/>
          <PasswordBox x:Name='PwdBox' Grid.Column='1' Style='{StaticResource ModernPasswordBox}'/>
          <TextBox x:Name='TxtPasswordVisible' Grid.Column='1' Style='{StaticResource ModernTextBox}' Visibility='Collapsed'/>
          <CheckBox x:Name='ChkShowPwd' Grid.Column='2' Content='显示' FontSize='12' Foreground='#475569' VerticalAlignment='Center' Margin='10,0,0,0' Cursor='Hand'/>
        </Grid>

        <DockPanel>
          <StackPanel DockPanel.Dock='Left' Orientation='Horizontal' VerticalAlignment='Center'>
            <TextBlock Text='巡检间隔' FontSize='12.5' Foreground='#475569' VerticalAlignment='Center' Margin='0,0,8,0'/>
            <ComboBox x:Name='CmbInterval' Width='112' Height='30' FontSize='12.5' VerticalContentAlignment='Center'>
              <ComboBoxItem Content='5 秒' Tag='5'/>
              <ComboBoxItem Content='10 秒 (推荐)' Tag='10'/>
              <ComboBoxItem Content='15 秒' Tag='15'/>
              <ComboBoxItem Content='30 秒' Tag='30'/>
            </ComboBox>
          </StackPanel>

          <StackPanel DockPanel.Dock='Right' Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
            <TextBlock x:Name='LblSaveHint' Text='' FontSize='12' Foreground='#16A34A' VerticalAlignment='Center' Margin='0,0,10,0'/>
            <Button x:Name='BtnSaveCred' Style='{StaticResource SecondaryButton}' Content='保存账号' Padding='14,6'/>
          </StackPanel>
        </DockPanel>
      </StackPanel>
    </Border>

    <!-- Log Card -->
    <Border Grid.Row='3' Background='#FFFFFF' BorderBrush='#E2E8F0' BorderThickness='1' CornerRadius='12' Padding='14,12'>
      <Grid>
        <Grid.RowDefinitions>
          <RowDefinition Height='Auto'/>
          <RowDefinition Height='*'/>
        </Grid.RowDefinitions>
        <DockPanel Grid.Row='0' Margin='0,0,0,8'>
          <TextBlock Text='实时运行记录' FontSize='13.5' FontWeight='SemiBold' Foreground='#0F172A' VerticalAlignment='Center'/>
          <StackPanel DockPanel.Dock='Right' Orientation='Horizontal' HorizontalAlignment='Right'>
            <Button x:Name='BtnOpenLog' Style='{StaticResource LinkButton}' Content='打开日志目录' Margin='0,0,12,0'/>
            <Button x:Name='BtnClearLog' Style='{StaticResource LinkButton}' Content='清空显示'/>
          </StackPanel>
        </DockPanel>
        <Border Grid.Row='1' Background='#F8FAFC' BorderBrush='#E2E8F0' BorderThickness='1' CornerRadius='8' Padding='4,5'>
          <ScrollViewer x:Name='LogScroll'
                        Height='208'
                        VerticalScrollBarVisibility='Auto'
                        HorizontalScrollBarVisibility='Disabled'>
            <StackPanel x:Name='LogPanel' Orientation='Vertical'/>
          </ScrollViewer>
        </Border>
      </Grid>
    </Border>

    <!-- Compact Update Banner -->
    <Border x:Name='UpdateBanner' Grid.Row='4' Background='#EFF6FF' BorderBrush='#93C5FD' BorderThickness='1' CornerRadius='10' Padding='11,7' Margin='0,10,0,0' Visibility='Collapsed'>
      <DockPanel>
        <StackPanel DockPanel.Dock='Right' Orientation='Horizontal' VerticalAlignment='Center' Margin='8,0,0,0'>
          <Button x:Name='BtnBannerDismiss' Style='{StaticResource SecondaryButton}' Content='暂不更新' Padding='9,4' FontSize='11.5' Margin='0,0,6,0'/>
          <Button x:Name='BtnBannerUpdate' Style='{StaticResource PrimaryButton}' Content='立即更新' Padding='11,4' FontSize='11.5'/>
        </StackPanel>
        <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
          <Border x:Name='UpdateBannerBadge' Background='#DBEAFE' CornerRadius='9' Padding='6,2' Margin='0,0,8,0' VerticalAlignment='Center'>
            <TextBlock x:Name='UpdateBannerBadgeText' Text='新版本' FontSize='10.5' FontWeight='SemiBold' Foreground='#1D4ED8'/>
          </Border>
          <TextBlock x:Name='UpdateBannerText' Text='发现新版本' FontSize='12' FontWeight='Medium' Foreground='#1E3A8A' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>
        </StackPanel>
      </DockPanel>
    </Border>

    <!-- Footer -->
    <DockPanel Grid.Row='5' Margin='2,12,2,0'>
      <StackPanel DockPanel.Dock='Left' Orientation='Horizontal' VerticalAlignment='Center'>
        <Grid>
          <Button x:Name='BtnAbout' Style='{StaticResource InfoIconButton}'/>
          <Popup x:Name='AboutPopup'
                 PlacementTarget='{Binding ElementName=BtnAbout}'
                 Placement='Top'
                 HorizontalOffset='-2'
                 VerticalOffset='-8'
                 StaysOpen='False'
                 AllowsTransparency='True'
                 PopupAnimation='Fade'>
            <Border Margin='6' Background='#FFFFFF' BorderBrush='#CBD5E1' BorderThickness='1' CornerRadius='11' Padding='14,11' Width='288'>
              <Border.Effect>
                <DropShadowEffect Color='#0F172A' BlurRadius='14' ShadowDepth='3' Opacity='0.14'/>
              </Border.Effect>
              <StackPanel>
                <DockPanel Margin='0,0,0,8'>
                  <TextBlock Text='开发者信息' FontSize='12.5' FontWeight='Bold' Foreground='#0F172A' VerticalAlignment='Center'/>
                  <TextBlock DockPanel.Dock='Right' Text='INWLY · v1.1.2' FontSize='11.5' FontWeight='SemiBold' Foreground='#2563EB' HorizontalAlignment='Right' VerticalAlignment='Center'/>
                </DockPanel>
                <Border Height='1' Background='#F1F5F9' Margin='0,0,0,8'/>
                <DockPanel Margin='0,0,0,7'>
                  <TextBlock Text='GitHub' Width='78' FontSize='12' Foreground='#64748B' VerticalAlignment='Center'/>
                  <TextBlock x:Name='TxtGithubLink' Text='https://github.com/INWLY' FontSize='12' Foreground='#2563EB' TextDecorations='Underline' Cursor='Hand' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>
                </DockPanel>
                <DockPanel Margin='0,0,0,7'>
                  <TextBlock Text='HomePage' Width='78' FontSize='12' Foreground='#64748B' VerticalAlignment='Center'/>
                  <TextBlock x:Name='TxtHomeLink' Text='https://inwly.github.io/' FontSize='12' Foreground='#2563EB' TextDecorations='Underline' Cursor='Hand' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>
                </DockPanel>
                <DockPanel>
                  <TextBlock Text='微信' Width='78' FontSize='12' Foreground='#64748B' VerticalAlignment='Center'/>
                  <Button x:Name='BtnCopyWechat' DockPanel.Dock='Right' Style='{StaticResource SecondaryButton}' Content='复制' Padding='8,2' FontSize='11'/>
                  <TextBlock Text='INWLY_02' FontSize='12' FontWeight='SemiBold' FontFamily='Consolas, Microsoft YaHei UI' Foreground='#0F172A' VerticalAlignment='Center'/>
                </DockPanel>
              </StackPanel>
            </Border>
          </Popup>
        </Grid>
        <Grid Margin='6,0,0,0'>
          <Button x:Name='BtnCheckUpdate' Style='{StaticResource UpdateIconButton}'/>
          <Ellipse x:Name='UpdateDot' Width='7' Height='7' Fill='#EF4444' Stroke='#FFFFFF' StrokeThickness='1.2' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='0,1,1,0' IsHitTestVisible='False' Visibility='Collapsed'/>
        </Grid>
      </StackPanel>
      <Button x:Name='BtnExit' DockPanel.Dock='Right' Style='{StaticResource ExitPillButton}' Content='彻底退出'/>
      <TextBlock x:Name='LblFooterHint' Text='关闭窗口将最小化到托盘，点右侧按钮彻底退出' FontSize='11.5' Foreground='#94A3B8' VerticalAlignment='Center' HorizontalAlignment='Center' TextTrimming='CharacterEllipsis' Margin='8,0'/>
    </DockPanel>
  </Grid>
</Window>";

        public MainWindowController(bool startInTray)
        {
            _startInTray = startInTray;
            _window = (Window)XamlReader.Parse(WindowXaml);
            _window.SourceInitialized += delegate { TrayIconFactory.HideTitleBarIcon(_window); };

            _headerLogo = (Border)_window.FindName("HeaderLogo");
            _statusCard = (Border)_window.FindName("StatusCard");
            _particleCanvas = (Canvas)_window.FindName("ParticleCanvas");
            _statusPulseRing = (Border)_window.FindName("StatusPulseRing");
            _statusPulseScale = (ScaleTransform)_window.FindName("StatusPulseScale");
            _statusHalo = (Border)_window.FindName("StatusHalo");
            _statusDot = (System.Windows.Shapes.Ellipse)_window.FindName("StatusDot");
            _guardPill = (Border)_window.FindName("GuardPill");

            // 按需挂载的真实高斯发光效果（最小化到托盘时自动卸载释放显存/内存）
            _headerLogoGlow = new DropShadowEffect { Color = Hex("#2563EB"), BlurRadius = 18, ShadowDepth = 0, Opacity = 0.45 };
            _statusCardGlow = new DropShadowEffect { Color = Hex("#2563EB"), BlurRadius = 26, ShadowDepth = 0, Opacity = 0.28 };
            _statusDotGlow = new DropShadowEffect { Color = Hex("#2563EB"), BlurRadius = 12, ShadowDepth = 0, Opacity = 0.9 };
            _particleCanvasGlow = new DropShadowEffect { Color = Hex("#38BDF8"), BlurRadius = 10, ShadowDepth = 0, Opacity = 0.95 };
            _guardPillText = (TextBlock)_window.FindName("GuardPillText");
            _statusTitle = (TextBlock)_window.FindName("StatusTitle");
            _statusSub = (TextBlock)_window.FindName("StatusSub");
            _statusMeta = (TextBlock)_window.FindName("StatusMeta");
            _btnToggleMonitor = (Button)_window.FindName("BtnToggleMonitor");
            _btnCheckNow = (Button)_window.FindName("BtnCheckNow");
            _btnLogout = (Button)_window.FindName("BtnLogout");
            _chkAutostart = (CheckBox)_window.FindName("ChkAutostart");
            _lblAutostartState = (TextBlock)_window.FindName("LblAutostartState");

            _credBadge = (Border)_window.FindName("CredBadge");
            _credBadgeText = (TextBlock)_window.FindName("CredBadgeText");
            _txtUsername = (TextBox)_window.FindName("TxtUsername");
            _pwdBox = (PasswordBox)_window.FindName("PwdBox");
            _txtPasswordVisible = (TextBox)_window.FindName("TxtPasswordVisible");
            _chkShowPwd = (CheckBox)_window.FindName("ChkShowPwd");
            _cmbInterval = (ComboBox)_window.FindName("CmbInterval");
            _btnSaveCred = (Button)_window.FindName("BtnSaveCred");
            _lblSaveHint = (TextBlock)_window.FindName("LblSaveHint");

            _logScroll = (ScrollViewer)_window.FindName("LogScroll");
            _logPanel = (StackPanel)_window.FindName("LogPanel");
            _btnAbout = (Button)_window.FindName("BtnAbout");
            _btnCheckUpdate = (Button)_window.FindName("BtnCheckUpdate");
            _updateDot = (System.Windows.Shapes.Ellipse)_window.FindName("UpdateDot");
            _updateBanner = (Border)_window.FindName("UpdateBanner");
            _updateBannerBadge = (Border)_window.FindName("UpdateBannerBadge");
            _updateBannerBadgeText = (TextBlock)_window.FindName("UpdateBannerBadgeText");
            _updateBannerText = (TextBlock)_window.FindName("UpdateBannerText");
            _btnBannerUpdate = (Button)_window.FindName("BtnBannerUpdate");
            _btnBannerDismiss = (Button)_window.FindName("BtnBannerDismiss");
            _aboutPopup = (Popup)_window.FindName("AboutPopup");
            _txtGithubLink = (TextBlock)_window.FindName("TxtGithubLink");
            _txtHomeLink = (TextBlock)_window.FindName("TxtHomeLink");
            _btnCopyWechat = (Button)_window.FindName("BtnCopyWechat");
            _lblFooterHint = (TextBlock)_window.FindName("LblFooterHint");
            _btnOpenLog = (Button)_window.FindName("BtnOpenLog");
            _btnClearLog = (Button)_window.FindName("BtnClearLog");
            _btnExit = (Button)_window.FindName("BtnExit");

            // Setup System Tray
            _trayStatusItem = new WinForms.ToolStripMenuItem("状态：未启动");
            _trayStatusItem.Enabled = false;
            WinForms.ToolStripMenuItem openItem = new WinForms.ToolStripMenuItem("打开主界面");
            openItem.Font = new Font(openItem.Font, System.Drawing.FontStyle.Bold);
            openItem.Click += delegate { ShowWindowToFront(); };

            WinForms.ToolStripMenuItem checkItem = new WinForms.ToolStripMenuItem("立即检测 / 登录");
            checkItem.Click += delegate { _window.Dispatcher.BeginInvoke(new Action(OnCheckNowClicked)); };

            WinForms.ToolStripMenuItem logoutItem = new WinForms.ToolStripMenuItem("注销本机下线");
            logoutItem.Click += delegate { _window.Dispatcher.BeginInvoke(new Action(OnLogoutClicked)); };

            _trayToggleItem = new WinForms.ToolStripMenuItem("启动后台守护");
            _trayToggleItem.Click += delegate { _window.Dispatcher.BeginInvoke(new Action(OnToggleMonitorClicked)); };

            _trayAutostartItem = new WinForms.ToolStripMenuItem("开机自动启动");
            _trayAutostartItem.CheckOnClick = false;
            _trayAutostartItem.Click += delegate
            {
                _window.Dispatcher.BeginInvoke(new Action(delegate
                {
                    _chkAutostart.IsChecked = !(_chkAutostart.IsChecked == true);
                }));
            };

            WinForms.ToolStripMenuItem exitItem = new WinForms.ToolStripMenuItem("彻底退出");
            exitItem.Click += delegate { _window.Dispatcher.BeginInvoke(new Action(ExitApplication)); };

            WinForms.ContextMenuStrip menu = new WinForms.ContextMenuStrip();
            menu.Items.Add(_trayStatusItem);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(openItem);
            menu.Items.Add(checkItem);
            menu.Items.Add(logoutItem);
            menu.Items.Add(_trayToggleItem);
            menu.Items.Add(_trayAutostartItem);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(exitItem);

            _currentTrayIcon = TrayIconFactory.CreateTrayIcon(false, false);
            _lastTrayKey = "0_0";
            _trayIcon = new WinForms.NotifyIcon();
            _trayIcon.Icon = _currentTrayIcon;
            _trayIcon.Text = "AHU校园网自动登录助手 - 未守护";
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.Visible = true;
            _trayIcon.MouseClick += delegate(object s, WinForms.MouseEventArgs e)
            {
                if (e.Button == WinForms.MouseButtons.Left)
                {
                    ShowWindowToFront();
                }
            };
            _trayIcon.BalloonTipClicked += delegate
            {
                ShowWindowToFront();
            };

            WireEvents();
            InitOrbitParticles();
            LoadInitialState();
        }

        public Window Window
        {
            get { return _window; }
        }

        private void WireEvents()
        {
            _btnToggleMonitor.Click += delegate { OnToggleMonitorClicked(); };
            _btnCheckNow.Click += delegate { OnCheckNowClicked(); };
            _btnLogout.Click += delegate { OnLogoutClicked(); };
            _btnSaveCred.Click += delegate { SaveCredentialsFromUi(true); };
            _btnOpenLog.Click += delegate { OpenLogFolder(); };
            _btnClearLog.Click += delegate { _logPanel.Children.Clear(); };
            _aboutPopup.Closed += delegate { _aboutPopupClosedAt = DateTime.UtcNow; };
            _btnAbout.Click += delegate
            {
                if ((DateTime.UtcNow - _aboutPopupClosedAt).TotalMilliseconds < 250) return;
                _btnCopyWechat.Content = "复制";
                _aboutPopup.IsOpen = !_aboutPopup.IsOpen;
            };
            _btnCheckUpdate.Click += delegate { OnCheckUpdateClicked(); };
            _btnBannerDismiss.Click += delegate
            {
                if (_availableUpdate != null && _availableUpdate.IsUrgent) return;
                _updateBannerDismissed = true;
                RefreshUpdateBannerUi();
            };
            _btnBannerUpdate.Click += delegate
            {
                if (_availableUpdate != null && _availableUpdate.HasUpdate)
                {
                    StartUpdateDownloadAsync(_availableUpdate);
                }
                else
                {
                    OnCheckUpdateClicked();
                }
            };
            _txtGithubLink.MouseLeftButtonUp += delegate
            {
                try { Process.Start(new ProcessStartInfo("https://github.com/INWLY") { UseShellExecute = true }); } catch { }
                _aboutPopup.IsOpen = false;
            };
            _txtHomeLink.MouseLeftButtonUp += delegate
            {
                try { Process.Start(new ProcessStartInfo("https://inwly.github.io/") { UseShellExecute = true }); } catch { }
                _aboutPopup.IsOpen = false;
            };
            _btnCopyWechat.Click += delegate
            {
                try
                {
                    Clipboard.SetText("INWLY_02");
                    _btnCopyWechat.Content = "已复制";
                }
                catch
                {
                }
            };
            _btnExit.Click += delegate { ExitApplication(); };

            _chkAutostart.Checked += delegate { OnAutostartToggled(true); };
            _chkAutostart.Unchecked += delegate { OnAutostartToggled(false); };

            _cmbInterval.SelectionChanged += delegate
            {
                int sec = GetSelectedInterval();
                SettingsStore.SaveIntervalSeconds(sec);
                UpdateMetaText();
            };

            _chkShowPwd.Checked += delegate
            {
                _suppressPwdSync = true;
                _txtPasswordVisible.Text = _pwdBox.Password;
                _pwdBox.Visibility = Visibility.Collapsed;
                _txtPasswordVisible.Visibility = Visibility.Visible;
                _suppressPwdSync = false;
            };
            _chkShowPwd.Unchecked += delegate
            {
                _suppressPwdSync = true;
                _pwdBox.Password = _txtPasswordVisible.Text;
                _txtPasswordVisible.Visibility = Visibility.Collapsed;
                _pwdBox.Visibility = Visibility.Visible;
                _suppressPwdSync = false;
            };

            _pwdBox.PasswordChanged += delegate
            {
                if (!_suppressPwdSync)
                {
                    _hasSavedPasswordPlaceholder = false;
                    _lblSaveHint.Text = "";
                }
            };
            _txtPasswordVisible.TextChanged += delegate
            {
                if (!_suppressPwdSync)
                {
                    _hasSavedPasswordPlaceholder = false;
                    _lblSaveHint.Text = "";
                }
            };
            _txtUsername.TextChanged += delegate
            {
                _lblSaveHint.Text = "";
            };

            _window.Closing += OnWindowClosing;
            _window.Loaded += OnWindowLoaded;
            _window.IsVisibleChanged += delegate
            {
                _isWindowVisibleCached = _window.IsVisible;
                UpdateParticleLoopState();
                if (_window.IsVisible)
                {
                    _lastVisualSig = "";
                    UpdateVisualStatus(_lastNetworkState, _lastStatusTitle, _lastStatusSub, _isMonitoring);
                    UpdateMetaText();
                    ScrollLogToBottom();
                    RefreshUpdateBannerUi();
                    if ((DateTime.UtcNow - _lastUpdateCheckUtc).TotalMinutes >= 30)
                    {
                        RunSilentUpdateCheckAsync(300);
                    }
                }
            };

            NetworkChange.NetworkAddressChanged += delegate { TriggerFastWakeup(); };
            NetworkChange.NetworkAvailabilityChanged += delegate { TriggerFastWakeup(); };
        }

        private void LoadInitialState()
        {
            // Interval
            int savedInterval = SettingsStore.LoadIntervalSeconds();
            int idx = 1; // default 10s
            for (int i = 0; i < _cmbInterval.Items.Count; i++)
            {
                ComboBoxItem item = _cmbInterval.Items[i] as ComboBoxItem;
                if (item != null && item.Tag != null && item.Tag.ToString() == savedInterval.ToString())
                {
                    idx = i;
                    break;
                }
            }
            _cmbInterval.SelectedIndex = idx;

            // Saved credentials
            SavedCredential cred = CredentialStore.Load();
            if (cred != null)
            {
                _txtUsername.Text = cred.Username;
                _savedPasswordCache = cred.Password;
                _suppressPwdSync = true;
                _pwdBox.Password = cred.Password;
                _txtPasswordVisible.Text = cred.Password;
                _hasSavedPasswordPlaceholder = true;
                _suppressPwdSync = false;
                UpdateCredBadge(true, "已加密保存");
            }
            else
            {
                UpdateCredBadge(false, "未配置");
            }

            // Autostart (if moved to a new portable folder, auto-sync the startup path)
            AutostartManager.SyncCurrentPathIfEnabled();
            bool autoEnabled = AutostartManager.IsEnabled();
            _suppressAutostartEvent = true;
            _chkAutostart.IsChecked = autoEnabled;
            _lblAutostartState.Text = autoEnabled ? "已开启" : "未开启";
            _lblAutostartState.Foreground = BrushOf(autoEnabled ? "#16A34A" : "#64748B");
            _trayAutostartItem.Checked = autoEnabled;
            _suppressAutostartEvent = false;

            // Prune logs older than 30 days on startup, then load recent 30 rows
            AppLogger.PruneExpiredLogs();
            List<string> recent = AppLogger.ReadRecent(30);
            for (int i = 0; i < recent.Count; i++)
            {
                AddLogRowFromRaw(recent[i]);
            }
            ScrollLogToBottom();

            UpdateVisualStatus(VisualState.Stopped, "后台守护未启动",
                cred != null ? "账号已就绪，点击右侧按钮即可开启自动断线重连" : "请先在下方填写校园网账号和密码",
                false);
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            bool resumeMonitor = SettingsStore.ConsumeResumeMonitorAfterUpdate();
            _periodicUpdateTimer = new System.Threading.Timer(delegate
            {
                if (!_isExiting) RunSilentUpdateCheckAsync(0);
            }, null, TimeSpan.FromHours(2), TimeSpan.FromHours(2));

            if (_startInTray)
            {
                SavedCredential cred = CredentialStore.Load();
                if (cred != null)
                {
                    _window.Hide();
                    StartMonitoring();
                    Task.Run(delegate { Thread.Sleep(2500); TrayIconFactory.TrimMemory(); });
                }
                else
                {
                    ShowWindowToFront();
                    LogUi("开机自启已运行，但尚未配置账号，请先保存账号。");
                }
                // 静默托盘模式同样检查更新（延迟 5 秒等校园网认证就绪）
                RunSilentUpdateCheckAsync(5000);
            }
            else
            {
                ScrollLogToBottom();
                if (resumeMonitor && CredentialStore.Load() != null)
                {
                    LogUi("更新完成（当前 v" + AppUpdater.CurrentVersion + "），已自动恢复后台守护。");
                    StartMonitoring();
                    RunSilentUpdateCheckAsync(3000);
                }
                else
                {
                    // Run a fast non-blocking initial probe so user immediately sees real network status
                    RunInitialProbeAsync();
                    RunSilentUpdateCheckAsync(800);
                }
            }
        }

        private void RunSilentUpdateCheckAsync(int delayMs)
        {
            if (Interlocked.CompareExchange(ref _silentUpdateCheckRunning, 1, 0) != 0) return;
            Task.Run(delegate
            {
                try
                {
                    if (delayMs > 0) Thread.Sleep(delayMs);
                    if (_isExiting) return;
                    AppUpdater.CleanupResidualFiles();
                    UpdateCheckResult info = AppUpdater.CheckForUpdate();
                    if (info != null && info.Success)
                    {
                        _lastUpdateCheckUtc = DateTime.UtcNow;
                        if (info.HasUpdate)
                        {
                            _window.Dispatcher.BeginInvoke(new Action(delegate
                            {
                                ApplyDetectedUpdate(info, false);
                            }));
                        }
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _silentUpdateCheckRunning, 0);
                }
            });
        }

        private void ApplyDetectedUpdate(UpdateCheckResult info, bool fromManualCheck)
        {
            if (info == null || !info.HasUpdate) return;
            bool isNewTag = !string.Equals(_notifiedUpdateTag, info.TagName, StringComparison.OrdinalIgnoreCase);
            _availableUpdate = info;
            _updateDot.Visibility = Visibility.Visible;
            _btnCheckUpdate.ToolTip = (info.IsUrgent ? "发现紧急更新 " : "发现新版本 ") + info.TagName + "，点击更新";

            if (isNewTag)
            {
                _notifiedUpdateTag = info.TagName;
                _updateBannerDismissed = false;
                if (!fromManualCheck)
                {
                    LogUi((info.IsUrgent ? "发现紧急更新 " : "发现新版本 ") + info.TagName + "（当前 v" + AppUpdater.CurrentVersion + "）。");
                    if (info.IsUrgent)
                    {
                        ShowDesktopNotification("紧急更新提醒 " + info.TagName,
                            "发现重要/紧急更新，请立即更新以确保校园网功能正常！",
                            WinForms.ToolTipIcon.Warning);
                    }
                    else
                    {
                        ShowDesktopNotification("发现新版本 " + info.TagName,
                            "可在窗口下方点击「立即更新」一键升级，或选择「暂不更新」。",
                            WinForms.ToolTipIcon.Info);
                    }
                }
            }

            RefreshUpdateBannerUi();

            if (info.IsUrgent && !fromManualCheck && !_urgentPromptOpen && !_isBusyUpdate)
            {
                if (!_window.IsVisible) _window.Show();
                if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
                _window.Activate();
                _window.Dispatcher.BeginInvoke(new Action(delegate
                {
                    ShowUrgentUpdatePrompt(info);
                }));
            }
        }

        private void RefreshUpdateBannerUi()
        {
            if (_availableUpdate == null || !_availableUpdate.HasUpdate || (_updateBannerDismissed && !_availableUpdate.IsUrgent))
            {
                _updateBanner.Visibility = Visibility.Collapsed;
                return;
            }

            if (_availableUpdate.IsUrgent)
            {
                _updateBanner.Background = BrushOf("#FEF2F2");
                _updateBanner.BorderBrush = BrushOf("#FCA5A5");
                _updateBannerBadge.Background = BrushOf("#FEE2E2");
                _updateBannerBadgeText.Foreground = BrushOf("#DC2626");
                _updateBannerBadgeText.Text = "紧急更新";
                _updateBannerText.Foreground = BrushOf("#991B1B");
                _updateBannerText.Text = "发现紧急版本 " + _availableUpdate.TagName + "，必须立即更新";
                _btnBannerDismiss.Visibility = Visibility.Collapsed;
                _btnBannerUpdate.Background = BrushOf("#DC2626");
            }
            else
            {
                _updateBanner.Background = BrushOf("#EFF6FF");
                _updateBanner.BorderBrush = BrushOf("#93C5FD");
                _updateBannerBadge.Background = BrushOf("#DBEAFE");
                _updateBannerBadgeText.Foreground = BrushOf("#1D4ED8");
                _updateBannerBadgeText.Text = "新版本";
                _updateBannerText.Foreground = BrushOf("#1E3A8A");
                _updateBannerText.Text = "发现新版本 " + _availableUpdate.TagName + "（当前 v" + AppUpdater.CurrentVersion + "）";
                _btnBannerDismiss.Visibility = Visibility.Visible;
                _btnBannerUpdate.Background = BrushOf("#2563EB");
            }

            if (!string.IsNullOrEmpty(_availableUpdate.ReleaseNotes))
            {
                _updateBanner.ToolTip = _availableUpdate.ReleaseNotes;
            }
            _btnBannerUpdate.IsEnabled = !_isBusyUpdate;
            _btnBannerDismiss.IsEnabled = !_isBusyUpdate;
            _updateBanner.Visibility = Visibility.Visible;
        }

        private void ShowUrgentUpdatePrompt(UpdateCheckResult info)
        {
            if (_urgentPromptOpen || _isBusyUpdate || info == null) return;
            _urgentPromptOpen = true;
            try
            {
                string prompt = "检测到紧急更新：" + info.TagName + "（当前版本：v" + AppUpdater.CurrentVersion + "）\n本版本为重要修复/紧急更新，需要立即更新后继续使用。";
                if (!string.IsNullOrEmpty(info.ReleaseNotes))
                {
                    string brief = info.ReleaseNotes.Length > 360 ? (info.ReleaseNotes.Substring(0, 360) + "...") : info.ReleaseNotes;
                    prompt += "\n\n更新说明：\n" + brief;
                }
                prompt += "\n\n点击「确定」立即自动下载并更新（更新后自动保留账号、日志及后台守护状态）。";
                if (_window.IsVisible)
                {
                    MessageBox.Show(_window, prompt, "紧急更新提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else
                {
                    MessageBox.Show(prompt, "紧急更新提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            finally
            {
                _urgentPromptOpen = false;
            }
            StartUpdateDownloadAsync(info);
        }

        private async void OnCheckUpdateClicked()
        {
            if (_isBusyUpdate) return;
            _isBusyUpdate = true;
            _btnCheckUpdate.IsEnabled = false;
            _btnBannerUpdate.IsEnabled = false;
            _btnBannerDismiss.IsEnabled = false;
            _btnCheckUpdate.ToolTip = "正在检查更新...";
            LogUi("正在检查新版本（当前 v" + AppUpdater.CurrentVersion + "）...");

            UpdateCheckResult info = null;
            await Task.Run(delegate { info = AppUpdater.CheckForUpdate(); });

            if (info == null || !info.Success)
            {
                _isBusyUpdate = false;
                _btnCheckUpdate.IsEnabled = true;
                _btnCheckUpdate.ToolTip = "检查更新 (v" + AppUpdater.CurrentVersion + ")";
                RefreshUpdateBannerUi();
                string err = (info != null && !string.IsNullOrEmpty(info.Error)) ? info.Error : "检查更新失败，请稍后重试。";
                LogUi("检查更新失败：" + err);
                if (MessageBox.Show(_window, err + "\n\n是否用浏览器打开 GitHub Releases 页面手动查看？",
                        "检查更新", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                {
                    try { Process.Start(new ProcessStartInfo(AppUpdater.ReleasesLatestUrl) { UseShellExecute = true }); } catch { }
                }
                return;
            }

            _lastUpdateCheckUtc = DateTime.UtcNow;

            if (!info.HasUpdate)
            {
                _isBusyUpdate = false;
                _availableUpdate = null;
                _btnCheckUpdate.IsEnabled = true;
                _updateDot.Visibility = Visibility.Collapsed;
                _btnCheckUpdate.ToolTip = "检查更新 (v" + AppUpdater.CurrentVersion + ")";
                RefreshUpdateBannerUi();
                LogUi("当前已是最新版本（v" + AppUpdater.CurrentVersion + "）。");
                MessageBox.Show(_window, "当前已是最新版本（v" + AppUpdater.CurrentVersion + "），无需更新。",
                    "检查更新", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _isBusyUpdate = false;
            _btnCheckUpdate.IsEnabled = true;
            ApplyDetectedUpdate(info, true);
            LogUi((info.IsUrgent ? "发现紧急更新 " : "发现新版本 ") + info.TagName + "（当前 v" + AppUpdater.CurrentVersion + "）。");

            if (info.IsUrgent)
            {
                ShowUrgentUpdatePrompt(info);
                return;
            }

            string prompt = "发现新版本：" + info.TagName + "（当前版本：v" + AppUpdater.CurrentVersion + "）";
            if (!string.IsNullOrEmpty(info.ReleaseNotes))
            {
                string brief = info.ReleaseNotes.Length > 360 ? (info.ReleaseNotes.Substring(0, 360) + "...") : info.ReleaseNotes;
                prompt += "\n\n更新说明：\n" + brief;
            }
            prompt += "\n\n是否立即自动下载并更新？\n（更新完成后将自动重启，账号、日志及后台守护状态完全保留）";

            if (MessageBox.Show(_window, prompt, "发现新版本", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            StartUpdateDownloadAsync(info);
        }

        private async void StartUpdateDownloadAsync(UpdateCheckResult info)
        {
            if (_isBusyUpdate || info == null) return;
            _isBusyUpdate = true;
            _btnCheckUpdate.IsEnabled = false;
            _btnBannerUpdate.IsEnabled = false;
            _btnBannerDismiss.IsEnabled = false;
            _btnBannerUpdate.Content = "下载中...";

            LogUi("正在下载新版本 " + info.TagName + "，请稍候...");
            _lblFooterHint.Text = "正在下载更新 " + info.TagName + "...";

            string downloadedPath = null;
            string downloadErr = null;
            await Task.Run(delegate
            {
                try
                {
                    downloadedPath = AppUpdater.DownloadUpdateFile(info.DownloadUrl, delegate(int pct)
                    {
                        _window.Dispatcher.BeginInvoke(new Action(delegate
                        {
                            _lblFooterHint.Text = "正在下载更新 " + info.TagName + " (" + pct + "%)...";
                            _btnBannerUpdate.Content = "下载中 " + pct + "%";
                        }));
                    });
                }
                catch (Exception ex)
                {
                    downloadErr = ex.Message;
                }
            });

            if (string.IsNullOrEmpty(downloadedPath))
            {
                _isBusyUpdate = false;
                _btnCheckUpdate.IsEnabled = true;
                _btnBannerUpdate.Content = "立即更新";
                RefreshUpdateBannerUi();
                _lblFooterHint.Text = _isMonitoring ? "守护运行中：关闭窗口将最小化到托盘继续运行" : "关闭窗口将最小化到托盘，点右侧按钮彻底退出";
                LogUi("下载更新失败：" + (downloadErr ?? "网络异常"));
                if (MessageBox.Show(_window, "自动下载失败：" + (downloadErr ?? "无法连接 GitHub 下载服务器") +
                        "\n\n是否用浏览器打开 Releases 页面手动下载？",
                        "更新失败", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                {
                    try { Process.Start(new ProcessStartInfo(info.ReleasePageUrl) { UseShellExecute = true }); } catch { }
                }
                return;
            }

            try
            {
                bool wasMonitoring = _isMonitoring;
                SettingsStore.SetResumeMonitorAfterUpdate(wasMonitoring);
                LogUi("下载完成，正在应用更新并自动重启...");
                _lblFooterHint.Text = "正在替换程序并重启...";
                _btnBannerUpdate.Content = "重启中...";
                AppUpdater.LaunchReplaceAndRestart(downloadedPath);
                ExitApplication();
            }
            catch (Exception ex)
            {
                SettingsStore.SetResumeMonitorAfterUpdate(false);
                _isBusyUpdate = false;
                _btnCheckUpdate.IsEnabled = true;
                _btnBannerUpdate.Content = "立即更新";
                RefreshUpdateBannerUi();
                _lblFooterHint.Text = _isMonitoring ? "守护运行中：关闭窗口将最小化到托盘继续运行" : "关闭窗口将最小化到托盘，点右侧按钮彻底退出";
                LogUi("应用更新失败：" + ex.Message);
                MessageBox.Show(_window, "自动替换失败：" + ex.Message + "\n\n新版本已下载到：\n" + downloadedPath,
                    "更新提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        public void ShowWindowToFront()
        {
            _window.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (!_window.IsVisible) _window.Show();
                if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
                _window.Activate();
                _window.Topmost = true;
                _window.Topmost = false;
                _window.Focus();
            }));
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_isExiting) return;

            // 点击右上角关闭按钮始终静默最小化到右下角托盘（不发 Windows 通知），并主动释放后台空闲内存
            e.Cancel = true;
            _window.Hide();
            Task.Run(delegate { Thread.Sleep(400); TrayIconFactory.TrimMemory(); });
        }

        private void ExitApplication()
        {
            _isExiting = true;
            try
            {
                if (_periodicUpdateTimer != null)
                {
                    _periodicUpdateTimer.Dispose();
                    _periodicUpdateTimer = null;
                }
            }
            catch { }
            StopMonitoring(false);
            _particleActive = false;
            UpdateParticleLoopState();
            CleanupTray();
            _window.Close();
            Application.Current.Shutdown();
        }

        private void CleanupTray()
        {
            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                }
                if (_currentTrayIcon != null)
                {
                    _currentTrayIcon.Dispose();
                    _currentTrayIcon = null;
                }
            }
            catch
            {
            }
        }

        private int GetSelectedInterval()
        {
            ComboBoxItem item = _cmbInterval.SelectedItem as ComboBoxItem;
            int val;
            if (item != null && item.Tag != null && int.TryParse(item.Tag.ToString(), out val))
            {
                return val;
            }
            return 10;
        }

        private string GetCurrentPasswordInput()
        {
            return _chkShowPwd.IsChecked == true ? _txtPasswordVisible.Text : _pwdBox.Password;
        }

        private bool SaveCredentialsFromUi(bool showToast)
        {
            string user = (_txtUsername.Text ?? "").Trim();
            string pwd = GetCurrentPasswordInput();
            if (string.IsNullOrEmpty(pwd) && _hasSavedPasswordPlaceholder && !string.IsNullOrEmpty(_savedPasswordCache))
            {
                pwd = _savedPasswordCache;
            }

            if (string.IsNullOrEmpty(user))
            {
                MessageBox.Show(_window, "请输入校园网账号。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                _txtUsername.Focus();
                return false;
            }
            if (string.IsNullOrEmpty(pwd))
            {
                MessageBox.Show(_window, "请输入校园网密码。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                if (_chkShowPwd.IsChecked == true) _txtPasswordVisible.Focus(); else _pwdBox.Focus();
                return false;
            }

            try
            {
                CredentialStore.Save(user, pwd);
                _savedPasswordCache = pwd;
                _hasSavedPasswordPlaceholder = true;
                _credentialsUpdated = true;
                UpdateCredBadge(true, "已加密保存");
                if (showToast)
                {
                    _lblSaveHint.Text = "✓ 已加密保存";
                    LogUi("已加密保存校园网账号：" + user);
                }
                TriggerFastWakeup();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(_window, "保存账号失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private void OnAutostartToggled(bool enable)
        {
            if (_suppressAutostartEvent) return;
            try
            {
                AutostartManager.SetEnabled(enable);
                _lblAutostartState.Text = enable ? "已开启" : "未开启";
                _lblAutostartState.Foreground = BrushOf(enable ? "#16A34A" : "#64748B");
                _trayAutostartItem.Checked = enable;
                LogUi(enable ? "已开启开机自启。" : "已关闭开机自启。");
            }
            catch (Exception ex)
            {
                _suppressAutostartEvent = true;
                _chkAutostart.IsChecked = !enable;
                _suppressAutostartEvent = false;
                MessageBox.Show(_window, "设置开机自启失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnToggleMonitorClicked()
        {
            if (_isMonitoring)
            {
                StopMonitoring(true);
            }
            else
            {
                // Auto-save if user typed credentials without clicking Save first
                string typedUser = (_txtUsername.Text ?? "").Trim();
                string typedPwd = GetCurrentPasswordInput();
                if (!string.IsNullOrEmpty(typedUser) && !string.IsNullOrEmpty(typedPwd))
                {
                    if (!SaveCredentialsFromUi(false)) return;
                }
                else if (CredentialStore.Load() == null)
                {
                    MessageBox.Show(_window, "请先填写校园网账号和密码，再启动后台守护。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    _txtUsername.Focus();
                    return;
                }
                StartMonitoring();
            }
        }

        private void StartMonitoring()
        {
            if (_isMonitoring) return;
            AutostartManager.RemoveLegacyTaskSilently();

            _isMonitoring = true;
            _monitorCts = new CancellationTokenSource();
            CancellationToken token = _monitorCts.Token;

            _btnToggleMonitor.Content = "停止守护";
            _btnToggleMonitor.Style = (Style)_window.Resources["DangerButton"];
            _trayToggleItem.Text = "停止守护";
            _lblFooterHint.Text = "守护运行中：关闭窗口将最小化到托盘继续运行";

            int interval = GetSelectedInterval();
            UpdateVisualStatus(VisualState.Working, "正在检测网络...", "正在检查校园网与外网连通性...", true);
            LogUi("后台守护已启动（每 " + interval + " 秒巡检一次）。");

            Task.Run(delegate { MonitorLoop(token); });
        }

        private void StopMonitoring(bool logAndUpdateUi)
        {
            if (!_isMonitoring) return;
            _isMonitoring = false;
            if (_monitorCts != null)
            {
                try { _monitorCts.Cancel(); } catch { }
                try { _wakeSignal.Set(); } catch { }
            }

            if (logAndUpdateUi)
            {
                _btnToggleMonitor.Content = "启动后台守护";
                _btnToggleMonitor.Style = (Style)_window.Resources["PrimaryButton"];
                _trayToggleItem.Text = "启动后台守护";
                _lblFooterHint.Text = "关闭窗口将最小化到托盘，点右侧按钮彻底退出";
                // 保持左侧网络状态指示灯与文字不变（如“网络正常”），仅关闭光效与切换守护状态
                UpdateVisualStatus(_lastNetworkState, _lastStatusTitle, _lastStatusSub, false);
                UpdateMetaText();
                LogUi("已停止后台守护。");
            }
        }

        private void TriggerFastWakeup()
        {
            if (_isMonitoring)
            {
                try { _wakeSignal.Set(); } catch { }
            }
        }

        private async void RunInitialProbeAsync()
        {
            PortalSession session = null;
            bool online = false;
            await Task.Run(delegate
            {
                session = CampusPortalClient.GetSession();
                online = CampusPortalClient.TestInternetOnline();
            });

            if (_isMonitoring) return;
            if (session != null && session.Reachable) _lastKnownIp = session.ClientIp;

            string ipText = string.IsNullOrEmpty(_lastKnownIp) ? "未获取到校园网 IP" : ("本机 IP：" + _lastKnownIp);
            if (online)
            {
                UpdateVisualStatus(VisualState.Online, "网络正常", ipText + " · 点击右侧开启自动重连", false);
            }
            else if (session != null && session.Reachable)
            {
                UpdateVisualStatus(VisualState.Warning, "当前已掉线", ipText + " · 点击「立即检测 / 登录」或启动守护", false);
            }
            else
            {
                UpdateVisualStatus(VisualState.Stopped, "未连接校园网", "未检测到校园网网关 (172.16.253.3)，请检查网线连接", false);
            }
            UpdateMetaText();
        }

        private async void OnLogoutClicked()
        {
            if (_isBusyLogout || _isBusyCheck) return;

            // 若用户在输入框填写了账号密码但未点击保存，先自动保存
            string typedUser = (_txtUsername.Text ?? "").Trim();
            string typedPwd = GetCurrentPasswordInput();
            if (!string.IsNullOrEmpty(typedUser) && !string.IsNullOrEmpty(typedPwd))
            {
                SaveCredentialsFromUi(false);
            }

            SavedCredential cred = CredentialStore.Load();
            if (cred == null)
            {
                MessageBox.Show(_window, "注销本机需要登录安大校园网自助服务平台，请先在下方填写并保存校园网账号密码。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string ipHint = string.IsNullOrEmpty(_lastKnownIp) ? "当前设备" : ("本机 (" + _lastKnownIp + ")");
            string confirmMsg = "确定要将 " + ipHint + " 从校园网注销并踢下线吗？";
            if (_isMonitoring)
            {
                confirmMsg += "\n\n注意：为防止立即自动重连，注销前会自动停止后台守护。";
            }
            if (MessageBox.Show(_window, confirmMsg, "确认注销下线", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            if (_isMonitoring)
            {
                StopMonitoring(true);
                LogUi("注销本机前已自动停止后台守护。");
            }

            _isBusyLogout = true;
            _btnLogout.IsEnabled = false;
            _btnCheckNow.IsEnabled = false;
            _btnLogout.Content = "注销中...";
            UpdateVisualStatus(VisualState.Working, "正在将本机注销下线...", "正在通过校园网自助服务系统强制踢下线，请稍候...", false);
            LogUi("正在执行本机强制注销下线...");

            try
            {
                PortalSession session = null;
                LogoutResult logoutRes = null;
                await Task.Run(delegate
                {
                    session = CampusPortalClient.GetSession();
                    logoutRes = CampusPortalClient.LogoutThisDevice(cred, session);
                });

                if (session != null && session.Reachable) _lastKnownIp = session.ClientIp;

                if (logoutRes != null && logoutRes.Success)
                {
                    LogUi(logoutRes.Message);
                    UpdateVisualStatus(VisualState.Stopped, "本机已注销下线", logoutRes.Message, false);
                }
                else
                {
                    string err = (logoutRes != null && !string.IsNullOrEmpty(logoutRes.Message)) ? logoutRes.Message : "注销未成功，请重试。";
                    LogUi(err);
                    UpdateVisualStatus(VisualState.Warning, "注销未生效", err, false);
                }
                UpdateMetaText();
            }
            finally
            {
                _isBusyLogout = false;
                _btnLogout.IsEnabled = true;
                _btnCheckNow.IsEnabled = true;
                _btnLogout.Content = "注销下线";
            }
        }

        private async void OnCheckNowClicked()
        {
            if (_isBusyCheck) return;

            // If user typed credentials, auto-save first
            string typedUser = (_txtUsername.Text ?? "").Trim();
            string typedPwd = GetCurrentPasswordInput();
            if (!string.IsNullOrEmpty(typedUser) && !string.IsNullOrEmpty(typedPwd))
            {
                SaveCredentialsFromUi(false);
            }

            _isBusyCheck = true;
            _btnCheckNow.IsEnabled = false;
            _btnCheckNow.Content = "检测中...";

            try
            {
                SavedCredential cred = CredentialStore.Load();
                PortalSession session = null;
                bool online = false;
                LoginResult loginRes = null;

                await Task.Run(delegate
                {
                    session = CampusPortalClient.GetSession();
                    online = CampusPortalClient.TestInternetOnline();
                    if (!online && session != null && session.Reachable && cred != null)
                    {
                        loginRes = CampusPortalClient.Login(cred, session);
                        if (loginRes.Accepted || loginRes.AlreadyOnline)
                        {
                            Thread.Sleep(1500);
                            online = CampusPortalClient.TestInternetOnline();
                        }
                    }
                });

                if (session != null && session.Reachable) _lastKnownIp = session.ClientIp;
                string ipText = string.IsNullOrEmpty(_lastKnownIp) ? "" : ("IP: " + _lastKnownIp + " · ");

                if (loginRes != null)
                {
                    if (online)
                    {
                        LogUi("手动检测：登录成功，外网已恢复（" + _lastKnownIp + "）。");
                        UpdateVisualStatus(VisualState.Online,
                            "网络正常",
                            ipText + "外网连通正常", _isMonitoring);
                    }
                    else
                    {
                        LogUi("手动检测：" + loginRes.Message);
                        UpdateVisualStatus(loginRes.IsAuthError ? VisualState.Error : VisualState.Warning,
                            loginRes.IsAuthError ? "登录失败" : "暂未恢复联网",
                            loginRes.Message, _isMonitoring);
                    }
                }
                else if (online)
                {
                    LogUi("手动检测：当前网络正常在线（" + (string.IsNullOrEmpty(_lastKnownIp) ? "外网可达" : "IP " + _lastKnownIp) + "）。");
                    UpdateVisualStatus(VisualState.Online,
                        "网络正常",
                        ipText + "当前已联网，无需重复登录", _isMonitoring);
                }
                else if (session == null || !session.Reachable)
                {
                    LogUi("手动检测：无法访问校园网认证页 172.16.253.3。");
                    UpdateVisualStatus(VisualState.Warning, "无法连接校园网网关", "请检查网线是否插好或网卡是否已获取 IP", _isMonitoring);
                }
                else
                {
                    LogUi("手动检测：当前已掉线，但尚未配置账号密码。");
                    MessageBox.Show(_window, "检测到当前未联网，请先在下方填写并保存校园网账号密码。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                }

                UpdateMetaText();
            }
            finally
            {
                _isBusyCheck = false;
                _btnCheckNow.IsEnabled = true;
                _btnCheckNow.Content = "立即检测 / 登录";
            }
        }

        private void MonitorLoop(CancellationToken token)
        {
            bool? wasOnline = null;
            DateTime authBackoffUntil = DateTime.MinValue;
            int consecutiveAuthErrors = 0;
            int hiddenPollCount = 0;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    PortalSession session = CampusPortalClient.GetSession();
                    if (session != null && session.Reachable)
                    {
                        _lastKnownIp = session.ClientIp;
                    }

                    bool online = CampusPortalClient.TestInternetOnline();

                    if (online)
                    {
                        consecutiveAuthErrors = 0;
                        authBackoffUntil = DateTime.MinValue;

                        if (wasOnline == false)
                        {
                            LogUi("网络已恢复在线（IP: " + _lastKnownIp + "）。");
                            ShowTrayNotice("校园网已自动重连", "网络连接已恢复正常（IP: " + _lastKnownIp + "）", WinForms.ToolTipIcon.Info);
                        }
                        else if (wasOnline == null)
                        {
                            LogUi("初始巡检：网络正常在线（IP: " + (string.IsNullOrEmpty(_lastKnownIp) ? "外网可达" : _lastKnownIp) + "）。");
                        }
                        wasOnline = true;

                        string sub = string.IsNullOrEmpty(_lastKnownIp)
                            ? "外网连通正常"
                            : ("校园网在线 · 本机 IP " + _lastKnownIp);
                        UpdateVisualStatus(VisualState.Online, "网络正常", sub, true);
                    }
                    else
                    {
                        // Fast 1.5s double-check to avoid single-packet jitter
                        if (token.WaitHandle.WaitOne(1500)) break;
                        bool retryOnline = CampusPortalClient.TestInternetOnline();
                        if (retryOnline)
                        {
                            wasOnline = true;
                            UpdateVisualStatus(VisualState.Online, "网络正常",
                                string.IsNullOrEmpty(_lastKnownIp) ? "外网连通正常" : ("校园网在线 · 本机 IP " + _lastKnownIp), true);
                        }
                        else if (session == null || !session.Reachable)
                        {
                            if (wasOnline != false)
                            {
                                LogUi("检测到网络断开且无法访问认证网关 (172.16.253.3)，等待网卡恢复...");
                            }
                            wasOnline = false;
                            UpdateVisualStatus(VisualState.Warning, "网络断开 · 等待网线/网关恢复",
                                "暂无法连接 172.16.253.3，网卡恢复后将自动登录", true);
                        }
                        else
                        {
                            if (wasOnline != false)
                            {
                                LogUi("检测到校园网掉线（IP: " + session.ClientIp + "），正在自动重连...");
                            }
                            wasOnline = false;

                            if (_credentialsUpdated)
                            {
                                _credentialsUpdated = false;
                                consecutiveAuthErrors = 0;
                                authBackoffUntil = DateTime.MinValue;
                            }

                            if (DateTime.UtcNow < authBackoffUntil)
                            {
                                int remain = (int)Math.Ceiling((authBackoffUntil - DateTime.UtcNow).TotalSeconds);
                                UpdateVisualStatus(VisualState.Error, "登录失败，请检查账号密码",
                                    "为防止锁号，约 " + remain + " 秒后重试（修改密码并保存后会立即生效）", true);
                            }
                            else
                            {
                                UpdateVisualStatus(VisualState.Working, "正在自动重新登录校园网...",
                                    "正在向 172.16.253.3 提交认证（IP: " + session.ClientIp + "）", true);

                                SavedCredential cred = CredentialStore.Load();
                                if (cred == null)
                                {
                                    LogUi("未找到已保存的账号密码，请先在界面保存账号。");
                                    UpdateVisualStatus(VisualState.Error, "缺少账号配置", "请打开界面填写并保存校园网账号密码", true);
                                    authBackoffUntil = DateTime.UtcNow.AddSeconds(60);
                                }
                                else
                                {
                                    LoginResult loginRes = CampusPortalClient.Login(cred, session);
                                    if (loginRes.Accepted)
                                    {
                                        consecutiveAuthErrors = 0;
                                        LogUi("自动认证已提交成功，正在验证外网连通性...");
                                        if (token.WaitHandle.WaitOne(2000)) break;
                                        if (CampusPortalClient.TestInternetOnline())
                                        {
                                            wasOnline = true;
                                            LogUi("自动重连成功！外网已恢复（IP: " + session.ClientIp + "）。");
                                            UpdateVisualStatus(VisualState.Online, "网络正常",
                                                "已自动重连 · 本机 IP " + session.ClientIp, true);
                                            ShowTrayNotice("校园网已自动重连", "已为你重新登录成功（IP: " + session.ClientIp + "）", WinForms.ToolTipIcon.Info);
                                        }
                                        else
                                        {
                                            LogUi("认证已通过，等待链路生效...");
                                            UpdateVisualStatus(VisualState.Working, "认证已通过 · 等待网络恢复",
                                                "将在下一次巡检确认外网状态", true);
                                        }
                                    }
                                    else if (loginRes.AlreadyOnline)
                                    {
                                        LogUi("网关提示 IP 已在线，但外网暂不可达，继续监测...");
                                        UpdateVisualStatus(VisualState.Warning, "网关提示已在线 · 外网波动中",
                                            "持续监测中，恢复后自动更新状态", true);
                                    }
                                    else if (loginRes.IsAuthError)
                                    {
                                        consecutiveAuthErrors++;
                                        int waitSec = Math.Min(300, 60 * consecutiveAuthErrors);
                                        authBackoffUntil = DateTime.UtcNow.AddSeconds(waitSec);
                                        LogUi("自动登录失败：" + loginRes.Message + "（" + waitSec + " 秒后重试）");
                                        UpdateVisualStatus(VisualState.Error, "登录失败，请检查账号密码", loginRes.Message, true);
                                        if (consecutiveAuthErrors == 1)
                                        {
                                            ShowTrayNotice("校园网自动登录失败", loginRes.Message, WinForms.ToolTipIcon.Warning);
                                        }
                                    }
                                    else
                                    {
                                        LogUi("自动登录未成功：" + loginRes.Message);
                                        UpdateVisualStatus(VisualState.Warning, "重连暂未成功 · 稍后自动重试", loginRes.Message, true);
                                    }
                                }
                            }
                        }
                    }

                    UpdateMetaText();
                }
                catch (Exception ex)
                {
                    LogUi("巡检过程发生异常：" + ex.Message);
                }

                if (!_isWindowVisibleCached)
                {
                    hiddenPollCount++;
                    if (hiddenPollCount >= 6)
                    {
                        hiddenPollCount = 0;
                        TrayIconFactory.TrimMemory();
                    }
                }
                else
                {
                    hiddenPollCount = 0;
                }

                int sleepSeconds = SettingsStore.LoadIntervalSeconds();
                WaitHandle.WaitAny(new WaitHandle[] { token.WaitHandle, _wakeSignal }, sleepSeconds * 1000);
            }
        }

        private void ShowTrayNotice(string title, string text, WinForms.ToolTipIcon icon)
        {
            _window.Dispatcher.BeginInvoke(new Action(delegate
            {
                try
                {
                    if (_trayIcon != null && !_window.IsVisible)
                    {
                        _trayIcon.ShowBalloonTip(3000, title, text, icon);
                    }
                }
                catch
                {
                }
            }));
        }

        private void ShowDesktopNotification(string title, string text, WinForms.ToolTipIcon icon)
        {
            _window.Dispatcher.BeginInvoke(new Action(delegate
            {
                try
                {
                    if (_trayIcon != null)
                    {
                        _trayIcon.ShowBalloonTip(5000, title, text, icon);
                    }
                }
                catch
                {
                }
            }));
        }

        private void UpdateCredBadge(bool configured, string text)
        {
            _window.Dispatcher.BeginInvoke(new Action(delegate
            {
                _credBadgeText.Text = text;
                if (configured)
                {
                    _credBadge.Background = BrushOf("#DCFCE7");
                    _credBadgeText.Foreground = BrushOf("#15803D");
                }
                else
                {
                    _credBadge.Background = BrushOf("#FEF3C7");
                    _credBadgeText.Foreground = BrushOf("#B45309");
                }
            }));
        }

        private void UpdateMetaText()
        {
            _lastCheckTime = DateTime.Now;
            if (!_isWindowVisibleCached) return;
            _window.Dispatcher.BeginInvoke(new Action(delegate
            {
                int sec = GetSelectedInterval();
                string nowStr = (_lastCheckTime == DateTime.MinValue ? DateTime.Now : _lastCheckTime).ToString("HH:mm:ss");
                if (_isMonitoring)
                {
                    _statusMeta.Text = "上次检测：" + nowStr + "  ·  每 " + sec + " 秒自动巡检";
                }
                else
                {
                    _statusMeta.Text = "上次检测：" + nowStr + "  ·  自动巡检未开启";
                }
            }));
        }

        private void InitOrbitParticles()
        {
            _particles.Clear();
            _particleCanvas.Children.Clear();

            // 16 颗高亮精致蓝色星尘微粒，由外层 ParticleCanvas 统一共享 1 个高斯发光滤镜（兼顾绝佳光效与极低开销）
            Random rng = new Random(2026);
            string[] palette = new string[] { "#E0F2FE", "#7DD3FC", "#38BDF8", "#60A5FA", "#3B82F6" };
            int count = 16;
            for (int i = 0; i < count; i++)
            {
                double size = 2.6 + (i % 3) * 0.9; // 2.6px ~ 4.4px 精致星点
                System.Windows.Shapes.Ellipse spark = new System.Windows.Shapes.Ellipse();
                spark.Width = size;
                spark.Height = size;
                spark.Fill = BrushOf(palette[i % palette.Length]);
                _particleCanvas.Children.Add(spark);

                _particles.Add(new OrbitParticle
                {
                    Visual = spark,
                    BasePhase = (i / (double)count) + (rng.NextDouble() - 0.5) * 0.025,
                    SpeedFactor = 0.82 + rng.NextDouble() * 0.34,
                    DriftPhase = rng.NextDouble() * Math.PI * 2.0,
                    DriftAmp = 1.4 + rng.NextDouble() * 2.3,
                    TwinkleSpeed = 1.9 + rng.NextDouble() * 1.8,
                    Size = size,
                    BaseOpacity = 0.78 + rng.NextDouble() * 0.22
                });
            }
        }

        private void UpdateParticleLoopState()
        {
            bool shouldRun = _particleActive && _window.IsVisible && !_isExiting;
            _particleCanvas.Visibility = shouldRun ? Visibility.Visible : Visibility.Collapsed;

            // 窗口可见且守护中：挂载完整高斯发光特效并启动呼吸动画；缩入托盘或停止守护：立即停止全部动画并卸载 Effect 释放显存与内存
            if (shouldRun)
            {
                if (_statusCard.Effect == null) _statusCard.Effect = _statusCardGlow;
                if (_statusDot.Effect == null) _statusDot.Effect = _statusDotGlow;
                if (_headerLogo.Effect == null) _headerLogo.Effect = _headerLogoGlow;
                if (_particleCanvas.Effect == null) _particleCanvas.Effect = _particleCanvasGlow;

                if (!_glowAnimating)
                {
                    _glowAnimating = true;

                    DoubleAnimation scaleAnim = new DoubleAnimation(0.95, 1.58, new Duration(TimeSpan.FromSeconds(1.8)));
                    scaleAnim.RepeatBehavior = RepeatBehavior.Forever;
                    scaleAnim.EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut };
                    _statusPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
                    _statusPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);

                    DoubleAnimation ringOpacityAnim = new DoubleAnimation(0.58, 0.0, new Duration(TimeSpan.FromSeconds(1.8)));
                    ringOpacityAnim.RepeatBehavior = RepeatBehavior.Forever;
                    ringOpacityAnim.EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut };
                    _statusPulseRing.BeginAnimation(UIElement.OpacityProperty, ringOpacityAnim);

                    DoubleAnimation cardGlowAnim = new DoubleAnimation(0.20, 0.42, new Duration(TimeSpan.FromSeconds(2.2)));
                    cardGlowAnim.AutoReverse = true;
                    cardGlowAnim.RepeatBehavior = RepeatBehavior.Forever;
                    cardGlowAnim.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
                    _statusCardGlow.BeginAnimation(DropShadowEffect.OpacityProperty, cardGlowAnim);
                }
            }
            else
            {
                if (_glowAnimating)
                {
                    _glowAnimating = false;
                    _statusPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    _statusPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    _statusPulseRing.BeginAnimation(UIElement.OpacityProperty, null);
                    _statusCardGlow.BeginAnimation(DropShadowEffect.OpacityProperty, null);
                }
                _statusPulseScale.ScaleX = 1.0;
                _statusPulseScale.ScaleY = 1.0;
                _statusPulseRing.Opacity = 0.0;

                _statusCard.Effect = null;
                _statusDot.Effect = null;
                _headerLogo.Effect = null;
                _particleCanvas.Effect = null;
            }

            if (shouldRun && !_particleRenderingHooked)
            {
                _particleRenderingHooked = true;
                if (!_particleClock.IsRunning) _particleClock.Start();
                CompositionTarget.Rendering += OnParticleRendering;
            }
            else if (!shouldRun && _particleRenderingHooked)
            {
                _particleRenderingHooked = false;
                CompositionTarget.Rendering -= OnParticleRendering;
            }
        }

        private void OnParticleRendering(object sender, EventArgs e)
        {
            double w = _statusCard.ActualWidth;
            double h = _statusCard.ActualHeight;
            if (w < 40 || h < 40) return;

            double r = 14.0;
            double sec = _particleClock.Elapsed.TotalSeconds;
            double lapPeriod = 15.0; // 每 15 秒舒缓绕外框一圈

            for (int i = 0; i < _particles.Count; i++)
            {
                OrbitParticle p = _particles[i];
                double t = (sec / lapPeriod) * p.SpeedFactor + p.BasePhase;
                t = t - Math.Floor(t);

                double offsetOut = Math.Sin(sec * 1.8 + p.DriftPhase) * p.DriftAmp;
                double twinkle = 0.28 + 0.72 * (0.5 + 0.5 * Math.Sin(sec * p.TwinkleSpeed + p.DriftPhase * 1.5));
                p.Visual.Opacity = p.BaseOpacity * twinkle;

                double px, py, nx, ny;
                PointOnRoundedRect(t, w, h, r, out px, out py, out nx, out ny);

                Canvas.SetLeft(p.Visual, px + nx * offsetOut - p.Size * 0.5);
                Canvas.SetTop(p.Visual, py + ny * offsetOut - p.Size * 0.5);
            }
        }

        private static void PointOnRoundedRect(double t, double w, double h, double r, out double x, out double y, out double nx, out double ny)
        {
            double lTop = Math.Max(0, w - 2.0 * r);
            double lSide = Math.Max(0, h - 2.0 * r);
            double arc = 0.5 * Math.PI * r;
            double total = 2.0 * lTop + 2.0 * lSide + 4.0 * arc;
            double d = t * total;

            // 1. 顶边 (左 -> 右)
            if (d <= lTop)
            {
                x = r + d; y = 0.5; nx = 0; ny = -1; return;
            }
            d -= lTop;

            // 2. 右上圆角 (-pi/2 -> 0)
            if (d <= arc)
            {
                double a = -0.5 * Math.PI + (d / r);
                nx = Math.Cos(a); ny = Math.Sin(a);
                x = (w - r) + r * nx; y = r + r * ny; return;
            }
            d -= arc;

            // 3. 右边 (上 -> 下)
            if (d <= lSide)
            {
                x = w - 0.5; y = r + d; nx = 1; ny = 0; return;
            }
            d -= lSide;

            // 4. 右下圆角 (0 -> pi/2)
            if (d <= arc)
            {
                double a = (d / r);
                nx = Math.Cos(a); ny = Math.Sin(a);
                x = (w - r) + r * nx; y = (h - r) + r * ny; return;
            }
            d -= arc;

            // 5. 底边 (右 -> 左)
            if (d <= lTop)
            {
                x = (w - r) - d; y = h - 0.5; nx = 0; ny = 1; return;
            }
            d -= lTop;

            // 6. 左下圆角 (pi/2 -> pi)
            if (d <= arc)
            {
                double a = 0.5 * Math.PI + (d / r);
                nx = Math.Cos(a); ny = Math.Sin(a);
                x = r + r * nx; y = (h - r) + r * ny; return;
            }
            d -= arc;

            // 7. 左边 (下 -> 上)
            if (d <= lSide)
            {
                x = 0.5; y = (h - r) - d; nx = -1; ny = 0; return;
            }
            d -= lSide;

            // 8. 左上圆角 (pi -> 3pi/2)
            double aEnd = Math.PI + (d / r);
            nx = Math.Cos(aEnd); ny = Math.Sin(aEnd);
            x = r + r * nx; y = r + r * ny;
        }

        private void SetGuardianGlowActive(bool active, string glowHex)
        {
            if (_lastGlowHex != glowHex)
            {
                _lastGlowHex = glowHex;
                System.Windows.Media.Color glowColor = Hex(glowHex);
                _statusCardGlow.Color = glowColor;
                _statusDotGlow.Color = glowColor;
                _statusPulseRing.Background = BrushOf(glowHex);
            }
            _particleActive = active;
            UpdateParticleLoopState();
        }

        private void UpdateVisualStatus(VisualState state, string title, string sub, bool monitoring)
        {
            _lastNetworkState = state;
            _lastStatusTitle = title;
            _lastStatusSub = sub;

            string sig = ((int)state) + "|" + (monitoring ? "1" : "0") + "|" + title + "|" + sub;
            // 窗口隐藏在托盘且状态完全没有变化时，直接跳过 WPF UI 线程调度，避免唤醒 UI 导致内存工作集缓慢上涨
            if (!_isWindowVisibleCached && sig == _lastVisualSig)
            {
                return;
            }

            _window.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (!_window.IsVisible && sig == _lastVisualSig) return;
                _lastVisualSig = sig;
                _statusTitle.Text = title;
                _statusSub.Text = sub;

                string dotHex;
                string haloHex;
                string borderHex;
                string glowHex;
                string cardTopHex = "#FFFFFF";

                switch (state)
                {
                    case VisualState.Online:
                        dotHex = "#2563EB"; haloHex = "#DBEAFE"; borderHex = "#60A5FA"; glowHex = "#2563EB"; cardTopHex = "#F0F7FF";
                        break;
                    case VisualState.Working:
                        dotHex = "#0EA5E9"; haloHex = "#E0F2FE"; borderHex = "#38BDF8"; glowHex = "#0EA5E9"; cardTopHex = "#EFF9FF";
                        break;
                    case VisualState.Warning:
                        dotHex = "#D97706"; haloHex = "#FEF3C7"; borderHex = "#FCD34D"; glowHex = "#F59E0B"; cardTopHex = "#FFFBEB";
                        break;
                    case VisualState.Error:
                        dotHex = "#DC2626"; haloHex = "#FEE2E2"; borderHex = "#FCA5A5"; glowHex = "#EF4444"; cardTopHex = "#FEF2F2";
                        break;
                    default:
                        dotHex = "#64748B"; haloHex = "#E2E8F0"; borderHex = "#E2E8F0"; glowHex = "#2563EB";
                        break;
                }

                _statusDot.Fill = BrushOf(dotHex);
                _statusHalo.Background = BrushOf(haloHex);

                // 未开启后台守护时：只用圆点颜色反映当前网络状态（如在线为蓝色），不显示彩色边框和任何灯效/粒子
                if (monitoring)
                {
                    _statusCard.BorderBrush = BrushOf(borderHex);
                    _statusCard.BorderThickness = new Thickness(1.5);
                    _statusCard.Background = GradientOf(cardTopHex);
                }
                else
                {
                    _statusCard.BorderBrush = BrushOf("#E2E8F0");
                    _statusCard.BorderThickness = new Thickness(1.0);
                    _statusCard.Background = BrushOf("#FFFFFF");
                }

                // 守护状态胶囊
                if (monitoring)
                {
                    _guardPillText.Text = "● 守护中";
                    _guardPill.Background = BrushOf(state == VisualState.Error ? "#FEE2E2" : "#DBEAFE");
                    _guardPillText.Foreground = BrushOf(state == VisualState.Error ? "#DC2626" : "#1D4ED8");
                }
                else
                {
                    _guardPillText.Text = "未守护";
                    _guardPill.Background = BrushOf("#F1F5F9");
                    _guardPillText.Foreground = BrushOf("#64748B");
                }

                // 开启后台守护时启用精致呼吸光效，未开启时恢复沉静
                SetGuardianGlowActive(monitoring, glowHex);

                // 更新托盘图标：开启后台守护=蓝色（账号错误=红色），未开启=灰色
                bool isErr = (state == VisualState.Error);
                string trayKey = (monitoring ? "1" : "0") + "_" + (isErr ? "1" : "0");
                if (_lastTrayKey != trayKey)
                {
                    _lastTrayKey = trayKey;
                    try
                    {
                        Icon nextIcon = TrayIconFactory.CreateTrayIcon(monitoring, isErr);
                        Icon oldIcon = _currentTrayIcon;
                        _currentTrayIcon = nextIcon;
                        _trayIcon.Icon = nextIcon;
                        if (oldIcon != null) oldIcon.Dispose();
                    }
                    catch
                    {
                    }
                }

                string shortTip = "AHU校园网助手 - " + title + (monitoring ? " (守护中)" : " (未守护)");
                if (shortTip.Length > 63) shortTip = shortTip.Substring(0, 63);
                _trayIcon.Text = shortTip;
                _trayStatusItem.Text = "状态：" + title + (monitoring ? " · 守护中" : " · 未守护");
            }));
        }

        private void ScrollLogToBottom()
        {
            try
            {
                _logScroll.UpdateLayout();
                _logScroll.ScrollToEnd();
            }
            catch
            {
            }
            _window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(delegate
            {
                try
                {
                    _logScroll.UpdateLayout();
                    _logScroll.ScrollToEnd();
                }
                catch
                {
                }
            }));
        }

        private void AddLogRow(string timeText, string msgText)
        {
            Border rowBorder = new Border();
            rowBorder.CornerRadius = new CornerRadius(4);
            rowBorder.Padding = new Thickness(5, 3.5, 5, 3.5);
            rowBorder.Background = System.Windows.Media.Brushes.Transparent;
            rowBorder.MouseEnter += delegate { rowBorder.Background = BrushOf("#EFF4FA"); };
            rowBorder.MouseLeave += delegate { rowBorder.Background = System.Windows.Media.Brushes.Transparent; };

            Grid row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(144) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock tbTime = new TextBlock();
            tbTime.Text = timeText;
            tbTime.FontFamily = MonoFont;
            tbTime.FontSize = 12;
            tbTime.Foreground = BrushOf("#64748B");
            tbTime.VerticalAlignment = VerticalAlignment.Top;
            tbTime.Margin = new Thickness(0, 1, 6, 0);
            Grid.SetColumn(tbTime, 0);

            TextBlock tbMsg = new TextBlock();
            tbMsg.Text = msgText;
            tbMsg.FontFamily = UiFont;
            tbMsg.FontSize = 12;
            tbMsg.TextWrapping = TextWrapping.Wrap;
            tbMsg.LineHeight = 19;
            tbMsg.VerticalAlignment = VerticalAlignment.Top;

            if (msgText.IndexOf("成功") >= 0 || msgText.IndexOf("恢复") >= 0 || msgText.IndexOf("正常在线") >= 0)
            {
                tbMsg.Foreground = BrushOf("#15803D");
            }
            else if (msgText.IndexOf("失败") >= 0 || msgText.IndexOf("错误") >= 0 || msgText.IndexOf("异常") >= 0)
            {
                tbMsg.Foreground = BrushOf("#DC2626");
            }
            else if (msgText.IndexOf("掉线") >= 0 || msgText.IndexOf("断开") >= 0 || msgText.IndexOf("无法") >= 0)
            {
                tbMsg.Foreground = BrushOf("#B45309");
            }
            else
            {
                tbMsg.Foreground = BrushOf("#334155");
            }
            Grid.SetColumn(tbMsg, 1);

            row.Children.Add(tbTime);
            row.Children.Add(tbMsg);
            rowBorder.Child = row;

            if (_logPanel.Children.Count >= 30)
            {
                _logPanel.Children.RemoveAt(0);
            }
            _logPanel.Children.Add(rowBorder);
        }

        private void AddLogRowFromRaw(string rawLine)
        {
            if (string.IsNullOrWhiteSpace(rawLine)) return;
            string cleaned = rawLine.Trim().Replace("（登录 Windows 后静默进入托盘运行）", "");
            Match fullMatch = Regex.Match(cleaned, @"^(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2})\s+(.*)$");
            if (fullMatch.Success)
            {
                AddLogRow(fullMatch.Groups[1].Value, fullMatch.Groups[2].Value);
                return;
            }
            Match timeOnly = Regex.Match(cleaned, @"^(\d{2}:\d{2}:\d{2})\s+(.*)$");
            if (timeOnly.Success)
            {
                AddLogRow(DateTime.Now.ToString("yyyy-MM-dd ") + timeOnly.Groups[1].Value, timeOnly.Groups[2].Value);
                return;
            }
            AddLogRow(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), cleaned);
        }

        private void LogUi(string message)
        {
            string formatted = AppLogger.Append(message);
            Action appendAction = delegate
            {
                AddLogRowFromRaw(formatted);
                ScrollLogToBottom();
            };
            if (_window.Dispatcher.CheckAccess())
            {
                appendAction();
            }
            else
            {
                _window.Dispatcher.BeginInvoke(appendAction);
            }
        }

        private void OpenLogFolder()
        {
            try
            {
                AppPaths.EnsureStateDir();
                Process.Start("explorer.exe", AppPaths.StateDir);
            }
            catch
            {
            }
        }

        private static System.Windows.Media.Color Hex(string hex)
        {
            return (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        }

        private static SolidColorBrush BrushOf(string hex)
        {
            SolidColorBrush b;
            if (!BrushCache.TryGetValue(hex, out b))
            {
                b = new SolidColorBrush(Hex(hex));
                b.Freeze();
                BrushCache[hex] = b;
            }
            return b;
        }

        private static System.Windows.Media.LinearGradientBrush GradientOf(string topHex)
        {
            System.Windows.Media.LinearGradientBrush b;
            if (!GradCache.TryGetValue(topHex, out b))
            {
                b = new System.Windows.Media.LinearGradientBrush(
                    Hex(topHex), Hex("#FFFFFF"), new System.Windows.Point(0, 0), new System.Windows.Point(1, 1));
                b.Freeze();
                GradCache[topHex] = b;
            }
            return b;
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            ServicePointManager.Expect100Continue = false;

            bool startInTray = false;
            bool cliCheck = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].Trim().ToLowerInvariant();
                if (a == "--tray" || a == "--silent") startInTray = true;
                if (a == "--check") cliCheck = true;
            }

            if (cliCheck)
            {
                bool ok = CampusPortalClient.TestInternetOnline();
                return ok ? 0 : 1;
            }

            string userSid = WindowsIdentity.GetCurrent().User.Value;
            string mutexName = "Local\\CampusNetworkGui-" + userSid;
            string pipeName = "CampusNetworkGuiPipe-" + userSid;

            bool createdNew;
            using (Mutex mutex = new Mutex(true, mutexName, out createdNew))
            {
                if (!createdNew)
                {
                    if (!startInTray)
                    {
                        SignalExistingInstance(pipeName);
                    }
                    return 0;
                }

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                MainWindowController controller = new MainWindowController(startInTray);
                StartPipeListener(pipeName, controller);

                if (startInTray)
                {
                    // Ensure Loaded fires properly even when starting in tray
                    controller.Window.ShowInTaskbar = false;
                    controller.Window.WindowState = WindowState.Minimized;
                    controller.Window.Show();
                    controller.Window.Hide();
                    controller.Window.ShowInTaskbar = true;
                    controller.Window.WindowState = WindowState.Normal;
                }
                else
                {
                    controller.Window.Show();
                }

                app.Run();
                return 0;
            }
        }

        private static void SignalExistingInstance(string pipeName)
        {
            try
            {
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out))
                {
                    client.Connect(1200);
                    byte[] msg = Encoding.UTF8.GetBytes("SHOW");
                    client.Write(msg, 0, msg.Length);
                    client.Flush();
                }
            }
            catch
            {
            }
        }

        private static void StartPipeListener(string pipeName, MainWindowController controller)
        {
            Task.Run(delegate
            {
                while (true)
                {
                    try
                    {
                        using (NamedPipeServerStream server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1))
                        {
                            server.WaitForConnection();
                            byte[] buf = new byte[16];
                            int n = server.Read(buf, 0, buf.Length);
                            if (n > 0)
                            {
                                controller.ShowWindowToFront();
                            }
                        }
                    }
                    catch
                    {
                        Thread.Sleep(500);
                    }
                }
            });
        }
    }
}
