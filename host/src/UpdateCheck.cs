using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable SYSLIB0014   // HttpWebRequest: .NET Framework(ReNow) 와 같은 코드로 쓰려고

namespace PcLink
{
    /// <summary>
    /// 업데이트 확인: 늘 GitHub 저장소(kgy9948/DeckNow)의 최신 릴리스(releases/latest)와 비교한다.
    /// 지금 버전 = 실행 파일 버전(설치 프로그램 · 릴리스 태그와 같은 번호).
    /// </summary>
    public static class UpdateCheck
    {
        public const string Repo = "kgy9948/TapDeck";
        public const string RepoUrl = "https://github.com/" + Repo;
        public const string App = "TapDeck";

        public sealed class Release
        {
            public Version Ver; public string Tag = "", Url = RepoUrl + "/releases", Notes = "", SetupUrl, SetupName, Error;
            /// <summary>설치 파일의 SHA-256 (소문자, 릴리스 정보에 없으면 null)</summary>
            public string SetupSha;
            public bool Newer => Ver != null && Ver > Current;
        }

        /// <summary>지금 실행 중인 버전 (x.y.z)</summary>
        public static Version Current
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }
        public static string CurrentText => Current.ToString(3);

        /// <summary>마지막으로 확인한 결과 (홈 화면 표시용)</summary>
        public static Release Last;
        public static event Action Checked;

        static Version ParseTag(string tag)
        {
            var m = Regex.Match(tag ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?");
            if (!m.Success) return null;
            return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
        }

        static string Str(string j, string key)
        {
            var m = Regex.Match(j, "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (!m.Success) return "";
            try { return Regex.Unescape(m.Groups[1].Value); } catch { return m.Groups[1].Value; }
        }

        static HttpWebRequest Req(string url)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = App + "/" + CurrentText;
            r.Accept = "application/vnd.github+json";
            r.Timeout = 15000; r.ReadWriteTimeout = 30000;
            r.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return r;
        }

        /// <summary>kgy9948.github.io/releases.json 에서 이 앱의 최신 정식 릴리스 JSON 한 개 (없거나 3시간보다 오래되면 null)</summary>
        static string SiteRelease()
        {
            string all;
            using (var resp = (HttpWebResponse)Req("https://kgy9948.github.io/releases.json").GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) all = sr.ReadToEnd();
            var g = Regex.Match(all, "\"generated\"\\s*:\\s*(\\d+)");
            if (!g.Success || DateTimeOffset.UtcNow.ToUnixTimeSeconds() - long.Parse(g.Groups[1].Value) > 3 * 3600) return null;
            string name = Repo.Substring(Repo.IndexOf('/') + 1);
            var at = Regex.Match(all, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\\[");
            if (!at.Success) return null;
            int i = at.Index + at.Length;
            while (i < all.Length)
            {
                while (i < all.Length && all[i] != '{' && all[i] != ']') i++;
                if (i >= all.Length || all[i] == ']') return null;
                int start = i, depth = 0; bool str = false;
                for (; i < all.Length; i++)
                {
                    char c = all[i];
                    if (str) { if (c == '\\') i++; else if (c == '"') str = false; continue; }
                    if (c == '"') str = true; else if (c == '{') depth++; else if (c == '}' && --depth == 0) { i++; break; }
                }
                string obj = all.Substring(start, i - start);
                if (!Regex.IsMatch(obj, "(?<!\\\\)\"prerelease\"\\s*:\\s*true")) return obj;
            }
            return null;
        }

        /// <summary>GitHub 의 최신 릴리스를 읽는다 (실패하면 Error 에 이유)</summary>
        public static Task<Release> Latest() => Task.Run(() =>
        {
            var r = new Release();
            try
            {
                // 사이트의 releases.json 을 먼저 (3시간 이내면 믿음): GitHub API 한도(시간당 60회)에 덜 걸림
                string j = null;
                try { j = SiteRelease(); } catch { }
                if (j == null)
                {
                    using (var resp = (HttpWebResponse)Req("https://api.github.com/repos/" + Repo + "/releases/latest").GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) j = sr.ReadToEnd();
                }
                r.Tag = Str(j, "tag_name");
                r.Ver = ParseTag(r.Tag);
                string html = Str(j, "html_url"); if (html.Length > 0 && html.Contains("/releases/")) r.Url = html;
                r.Notes = Str(j, "body");
                foreach (var (u, sha) in Assets(j))
                    if (Setup(u) is { } name) { r.SetupUrl = u; r.SetupName = name; r.SetupSha = sha; }
                if (r.Ver == null) r.Error = "릴리스 태그에서 버전을 읽지 못했습니다: " + r.Tag;
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse hr && hr.StatusCode == HttpStatusCode.NotFound)
            {
                r.Error = "GitHub 에 아직 릴리스가 없습니다";
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse hr && (int)hr.StatusCode == 403)
            {
                r.Error = "GitHub 요청 한도를 넘었습니다. 잠시 뒤 다시 확인하세요";
            }
            catch (Exception ex) { r.Error = ex.Message; }
            Last = r;
            try { Checked?.Invoke(); } catch { }
            return r;
        });

        /// <summary>릴리스 JSON 의 파일들: 주소 · SHA-256 (없으면 null)</summary>
        static IEnumerable<(string url, string sha)> Assets(string j)
        {
            System.Text.Json.Nodes.JsonArray l = null; try { l = System.Text.Json.Nodes.JsonNode.Parse(j)?["assets"] as System.Text.Json.Nodes.JsonArray; } catch (System.Text.Json.JsonException) { }
            foreach (var a in l ?? new()) if ((string)a?["browser_download_url"] is { } u) { var m = Regex.Match((string)a["digest"] ?? "", "^sha256:([0-9a-fA-F]{64})$"); yield return (u, m.Success ? m.Groups[1].Value.ToLowerInvariant() : null); }
        }
        /// <summary>이 앱을 낸 계정의 릴리스에 있는 설치 파일이면 그 이름, 아니면 null (저장소 이름은 바뀔 수 있어 계정까지만 봄)</summary>
        public static string Setup(string url)
        {
            var m = Regex.Match(url ?? "", "^https://github\\.com/" + Regex.Escape(Repo.Split('/')[0]) + @"/[\w.-]+/releases/download/[\w.-]+/(" + App + @"-[\d.]+-Setup\.exe)$", RegexOptions.IgnoreCase);
            return m.Success && !url.Contains("..") ? m.Groups[1].Value : null;
        }
        /// <summary>릴리스 정보에 확인 값이 없을 때: GitHub 에 그 태그를 묻고, 안 되면 사이트 목록에서 같은 주소를 찾는다</summary>
        static string FindSha(string tag, string url)
        {
            string Get(string u) { using var resp = (HttpWebResponse)Req(u).GetResponse(); using var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8); return sr.ReadToEnd(); }
            string In(string j) => Assets(j).Where(a => a.sha != null && a.url.Equals(url, StringComparison.OrdinalIgnoreCase)).Select(a => a.sha).FirstOrDefault();
            try { if (In(Get("https://api.github.com/repos/" + Repo + "/releases/tags/" + Uri.EscapeDataString(tag))) is { } d) return d; } catch (Exception ex) { Log.Write("확인 값을 읽지 못함 (GitHub): " + ex.Message); }
            try { return (System.Text.Json.Nodes.JsonNode.Parse(Get("https://kgy9948.github.io/releases.json"))?["repos"]?[Repo.Substring(Repo.IndexOf('/') + 1)] as System.Text.Json.Nodes.JsonArray)?.Select(x => In(x.ToJsonString())).FirstOrDefault(d => d != null); }
            catch (Exception ex) { Log.Write("확인 값을 읽지 못함 (사이트): " + ex.Message); return null; }
        }
        static FileStream _hold;
        /// <summary>받은 파일이 릴리스의 것과 같은지 보고, 설치할 때까지 아무도 바꾸지 못하게 붙잡아 둔다</summary>
        public static void Hold(string path, string sha)
        {
            _hold?.Dispose(); _hold = null;
            var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            string got = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s)).ToLowerInvariant();
            if (sha == null || got != sha) { s.Dispose(); try { File.Delete(path); } catch { } throw new IOException(I18n.T("받은 파일이 릴리스의 것과 달라 지웠습니다. 잠시 뒤 다시 해 보세요.")); }
            _hold = s;
        }
        /// <summary>받을 새 폴더. 관리자 권한으로 돌고 있으면 관리자만 쓸 수 있는 곳 (다른 프로그램이 파일을 끼워 넣지 못하게)</summary>
        static string NewFolder()
        {
            foreach (var old in new[] { Path.Combine(Path.GetTempPath(), App + "-update") }) try { if (Directory.Exists(old)) Directory.Delete(old, true); } catch { }
            string name = App + "-update-" + Guid.NewGuid().ToString("N")[..12];
            try { foreach (var d in Directory.GetDirectories(Path.GetTempPath(), App + "-update-*")) if (DateTime.UtcNow - Directory.GetCreationTimeUtc(d) > TimeSpan.FromDays(1)) Directory.Delete(d, true); } catch { }
            return MakeFolder(name);
        }
        /// <summary>이번에만 쓸 폴더. 관리자 권한이면 관리자만 쓸 수 있게</summary>
        internal static string MakeFolder(string name)
        {
            if (!Environment.IsPrivilegedProcess) return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), name)).FullName;
            var s = new System.Security.AccessControl.DirectorySecurity(); s.SetAccessRuleProtection(true, false);
            foreach (var id in new[] { System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, System.Security.Principal.WellKnownSidType.LocalSystemSid })
                s.AddAccessRule(new(new System.Security.Principal.SecurityIdentifier(id, null), System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit, System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            var made = new DirectoryInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), name)); System.IO.FileSystemAclExtensions.Create(made, s); return made.FullName;
        }

        /// <summary>설치 프로그램을 새 폴더에 받는다 (진행률 0~100). 릴리스에 적힌 SHA-256 과 같을 때만 돌려준다</summary>
        public static Task<string> Download(Release r, Action<int> progress, CancellationToken ct) => Task.Run(() =>
        {
            if (r?.SetupUrl == null) throw new InvalidOperationException("이 릴리스에는 설치 프로그램이 없습니다");
            string sha = Setup(r.SetupUrl) == null ? null : r.SetupSha ?? FindSha(r.Tag, r.SetupUrl);
            if (sha == null) throw new IOException(I18n.T("이 릴리스에는 파일이 진짜인지 확인할 값이 없어 설치하지 않습니다. 잠시 뒤 다시 해 보세요."));
            string dir = NewFolder();
            string path = Path.Combine(dir, r.SetupName), part = path + ".part";
            var req = Req(r.SetupUrl); req.Accept = "application/octet-stream";
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var src = resp.GetResponseStream())
            using (var dst = File.Create(part))
            {
                long total = resp.ContentLength, done = 0; int last = -1;
                var buf = new byte[81920]; int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    dst.Write(buf, 0, n); done += n;
                    if (total > 0) { int p = (int)(done * 100 / total); if (p != last) { last = p; progress?.Invoke(p); } }
                }
                if (total > 0 && done != total) throw new IOException("받은 크기가 맞지 않습니다 (" + done + " / " + total + ")");
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(part, path);
            Hold(path, sha);
            return path;
        });

        /// <summary>하루에 한 번만 (설정이 켜져 있을 때) — 확인했으면 true</summary>
        public static bool Due(DateTime lastUtc) => (DateTime.UtcNow - lastUtc).TotalHours >= 20;
    }
}
