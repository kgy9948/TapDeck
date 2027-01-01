using PcLink.UI;

using System.IO.Compression;

namespace PcLink;

/// <summary>화면 스트리밍 · 클립 미리보기에 쓰는 FFmpeg 받기 (%LOCALAPPDATA%\DeckNow\ffmpeg). ReNow 없이도 DeckNow 혼자 준비할 수 있게</summary>
public static class FfmpegSetup
{
    public const string Url = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";
    /// <summary>옛 이름의 폴더에 받아 둔 것이 있으면 거기</summary>
    public static string Dir { get { string l = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), old = Path.Combine(l, "DeckNow", "ffmpeg"); return Directory.Exists(old) ? old : Path.Combine(l, "TapDeck", "ffmpeg"); } }
    static Task<string> _busy;

    /// <summary>이미 받는 중이면 그 작업을 기다린다</summary>
    public static Task<string> Get(IProgress<int> progress)
    {
        if (_busy is { IsCompleted: false }) return _busy;
        return _busy = Download(progress);
    }

    /// <summary>BtbN 이 같은 릴리스에 올리는 SHA-256 목록에서 이 파일의 값 (없으면 null)</summary>
    public static string SumOf(string list, string file) => (list ?? "").Split('\n').Select(l => l.Trim().Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries))
        .Where(p => p.Length == 2 && p[0].Length == 64 && p[0].All(char.IsAsciiHexDigit) && p[1].Trim().TrimStart('*') == file).Select(p => p[0].ToLowerInvariant()).FirstOrDefault();

    /// <summary>시험용: 인터넷 대신</summary>
    public static Func<HttpMessageHandler> NetForTest;
    /// <summary>받아서, 함께 올라온 확인 값과 같을 때만 ffmpeg.exe 를 꺼낸다. 있던 것은 새것이 온전할 때만 바뀐다</summary>
    public static async Task<string> Download(IProgress<int> progress, string dir = null)
    {
        dir ??= Dir; Directory.CreateDirectory(dir);
        try { if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))).AvailableFreeSpace < 600L << 20) throw new IOException("PC 의 저장 공간이 모자랍니다"); } catch (ArgumentException) { }
        string work = Path.Combine(dir, "get-" + Guid.NewGuid().ToString("N")[..12]), zip = Path.Combine(work, "ffmpeg.zip"); Directory.CreateDirectory(work);
        try
        {
            using (var http = new HttpClient(NetForTest?.Invoke() ?? new HttpClientHandler()) { Timeout = TimeSpan.FromMinutes(60) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("TapDeck"); int cut = Url.LastIndexOf('/') + 1;
                for (int i = 0; ; i++)   // 새 빌드가 올라오는 사이였으면 목록과 파일이 어긋날 수 있어 한 번 더
                {
                    string want = SumOf(await http.GetStringAsync(Url[..cut] + "checksums.sha256"), Url[cut..]) ?? throw new IOException("FFmpeg 이 진짜인지 확인할 값을 받지 못했습니다. 잠시 뒤 다시 해 주세요.");
                    using var resp = await http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead);
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? 0, got = 0; int last = -1; string sum;
                    await using (var src = await resp.Content.ReadAsStreamAsync())
                    await using (var dst = File.Create(zip))
                    {
                        using var h = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256); var b = new byte[1 << 16]; int n;
                        while ((n = await src.ReadAsync(b)) > 0)
                        {
                            await dst.WriteAsync(b.AsMemory(0, n)); h.AppendData(b, 0, n); got += n;
                            if (total > 0 && (int)(got * 100 / total) is var p && p != last) { last = p; progress?.Report(p); }
                        }
                        sum = Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
                    }
                    if (total > 0 && got != total) throw new IOException("받은 크기가 맞지 않습니다");
                    if (sum == want) break;
                    Log.Write("받은 FFmpeg 의 확인 값이 다름"); if (i == 1) throw new IOException("받은 FFmpeg 이 올라온 것과 달라 쓰지 않았습니다. 잠시 뒤 다시 해 주세요.");
                }
            }
            string exe = await Task.Run(() =>
            {
                string fresh = Path.Combine(work, "ffmpeg.exe"), to = Path.Combine(dir, "ffmpeg.exe");
                using (var z = ZipFile.OpenRead(zip)) (z.Entries.FirstOrDefault(x => x.FullName.Replace('\\', '/').EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase)) ?? throw new IOException("압축 파일에서 ffmpeg.exe 를 찾지 못했습니다")).ExtractToFile(fresh, true);
                File.Move(fresh, to, true); return to;
            });
            Program.Screen?.ResetEncoders();
            Log.Write("FFmpeg 받음 → " + exe);
            return exe;
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    /// <summary>상태 글 + 받기 단추 (연동 페이지 · 초기 설정에서 같이 씀)</summary>
    public static (TButton btn, Label state) Row()
    {
        var state = L.Text(""); var btn = new TButton("FFmpeg 받기 (약 200MB)", BtnKind.Primary);
        void Show()
        {
            string ff = Program.Screen.Ffmpeg;
            state.Text = I18n.T(ff != null ? "준비됨 ✓" : "없음 · 화면 스트리밍에 필요합니다"); state.ForeColor = ff != null ? T.Cur.Good : T.Cur.Warn;
            btn.Visible = ff == null; btn.Enabled = true;
        }
        btn.Click += async (s, e) =>
        {
            btn.Enabled = false; state.Text = I18n.T("받는 중…"); state.ForeColor = T.Cur.Text;
            try { await Get(new Progress<int>(p => { if (!state.IsDisposed && !btn.Enabled) state.Text = I18n.T("받는 중…") + " " + p + "%"; })); if (!state.IsDisposed) Show(); }
            catch (Exception ex) { Log.Write("FFmpeg 받기 실패: " + ex.Message); if (!state.IsDisposed) { Show(); state.Text = I18n.T("받지 못했습니다: ") + I18n.T(ex.Message); } }
        };
        Show();
        return (btn, state);
    }
}
