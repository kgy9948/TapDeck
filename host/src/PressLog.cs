using System.Text.Json;
using System.Text.Json.Nodes;

namespace PcLink;

/// <summary>
/// 누름 기록과 '방금 누른 것 되돌리기' (1.10). 누르기 직전의 상태(볼륨 · 마이크 · 출력 장치 · 타이머 …)를 적어 두었다가 그대로 돌려놓는다.
/// 글자 입력 · 단축키 · 명령 · 녹화처럼 되돌릴 수 없는 것은 되돌릴 수 있는 척하지 않는다. 기록은 메모리에만 있고 TapDeck 을 끄면 사라진다
/// </summary>
public static class PressLog
{
    public sealed class Back { public string Text, Kind; public Func<Task> Do; }
    public sealed class Press
    {
        public int N; public DateTime At = DateTime.Now, Last = DateTime.Now; public string By = "", Key = "", Label = "", What = "", Message = ""; public bool Ok = true, Undone, Undoing; public int Times = 1, Steps;
        public readonly List<Back> Backs = new(); public DateTime Until = DateTime.MaxValue;
    }
    static readonly List<Press> _all = new(); static int _n; static readonly object _lock = new();
    static readonly AsyncLocal<Press> _cur = new(); static readonly AsyncLocal<(string by, string label)> _who = new();
    static readonly TimeSpan Keep = TimeSpan.FromMinutes(10);
    public static bool On => Program.Cfg?.PressLog != false;

    /// <summary>이 요청이 어느 기기의 어느 버튼인지</summary>
    public static void Who(string by, string label = null) => _who.Value = (by ?? _who.Value.by, label ?? _who.Value.label);

    /// <summary>버튼 하나를 눌러 실행하는 동안의 일을 한 줄로 묶는다. 뒤에서 이어지는 흐름이 바꾼 것도 같은 줄에 들어간다</summary>
    public static async Task<(string message, Press press)> Track(string key, string label, JsonNode action, Func<Task<string>> run)
    {
        if (!On || _cur.Value != null || key == null || key.StartsWith("editor|") || key.StartsWith("dialog|")) return (await run(), null);
        var p = new Press { Key = key, By = _who.Value.by ?? "", Label = label ?? _who.Value.label ?? "", What = Name(action) };
        Press seen = p;
        lock (_lock)
        {
            // 다이얼 · 슬라이더처럼 이어서 누르는 것은 한 줄로 (되돌리면 처음 상태로)
            var last = _all.Count > 0 ? _all[^1] : null;
            if (last != null && last.Key == key && last.By == p.By && !last.Undone && last.Backs.Count > 0 && DateTime.Now - last.Last < TimeSpan.FromSeconds(2.5) && Single(action)) { seen = last; last.Times++; last.Last = DateTime.Now; last.What = p.What; }
            else { p.N = ++_n; _all.Add(p); if (_all.Count > 200) _all.RemoveAt(0); }
        }
        _cur.Value = p;
        try { string m = await run(); lock (_lock) { seen.Message = m ?? ""; seen.Ok = true; if (seen != p) Merge(seen, p); } return (m, seen); }
        catch (Exception ex) { lock (_lock) { seen.Ok = false; seen.Message = ex.Message; } throw; }
        finally { _cur.Value = null; }
    }
    /// <summary>무엇을 했는지. 입력한 글자 · 보낸 내용은 비밀번호일 수 있어 적지 않는다</summary>
    static string Name(JsonNode a) => (string)a?["type"] switch { "text" => "글자 입력", "clipboard_text" => "클립보드에 글자 넣기", "command" => "명령 실행", "http" => "웹 요청", "url" => "웹 주소 열기", _ => DeckEditor.Summary(a) };
    static bool Single(JsonNode a) => (string)a?["type"] is "volume" or "app_volume" or "mic" or "renow_mixer" or "count";
    static void Merge(Press to, Press from) { foreach (var b in from.Backs) if (to.Backs.All(x => x.Kind != b.Kind)) to.Backs.Add(b); }

    static JsonNode J(object o) => JsonSerializer.SerializeToNode(o);
    static JsonNode Mixer(string list, Func<JsonNode, bool> f) { try { return (J(Audio.Mixer())?[list] as JsonArray)?.FirstOrDefault(f); } catch { return null; } }

    /// <summary>실행하기 직전에 부른다: 되돌릴 수 있는 동작이면 지금 상태를 적어 둔다. 돌려준 것을 성공한 뒤 Done 에</summary>
    public static async Task<Back> Before(JsonNode a, string key)
    {
        var p = _cur.Value; if (p == null) return null;
        Interlocked.Increment(ref p.Steps);
        try
        {
            string type = (string)a["type"]; Func<JsonNode, Task> run = n => Program.Deck.Run(n);
            Back B(string kind, string text, JsonObject back) => new() { Kind = kind, Text = text, Do = () => run(back) };
            switch (type)
            {
                case "volume":
                {
                    var (l, m) = SystemControl.GetVolume();
                    return B("volume", string.Format(I18n.T(m ? "PC 볼륨 {0} · 소리 꺼짐" : "PC 볼륨 {0}"), l), new() { ["type"] = "volume", ["level"] = l, ["mute"] = m ? "on" : "off" });
                }
                case "mic":
                {
                    bool? on = null; int? lv = null;
                    if (DevDry.On) on = DevDry.State("mic", ""); else { var d = Mixer("mics", x => (bool?)x?["default"] == true); if (d != null) { on = (bool?)d["muted"] != true; lv = (int?)d["volume"]; } }
                    if (a["level"] != null) return lv == null ? null : B("miclevel", string.Format(I18n.T("마이크 볼륨 {0}"), lv), new() { ["type"] = "mic", ["level"] = lv });
                    return on == null ? null : B("mic", on == true ? "마이크 켜짐" : "마이크 꺼짐", new() { ["type"] = "mic", ["mute"] = on == true ? "off" : "on" });
                }
                case "app_volume":
                {
                    string app = StateWatch.AppKey((string)a["app"]); int lv = 50; bool m;
                    if (DevDry.On) m = DevDry.State("app_mute", app) ?? false;
                    else { var s = Mixer("apps", x => (string)x?["id"] == app); if (s == null) return null; lv = (int?)s["volume"] ?? 100; m = (bool?)s["muted"] == true; }
                    return B("app:" + app, string.Format(I18n.T(m ? "{0} 볼륨 {1} · 소리 꺼짐" : "{0} 볼륨 {1}"), app, lv), new() { ["type"] = "app_volume", ["app"] = app, ["level"] = lv, ["mute"] = m ? "on" : "off" });
                }
                case "audio_device":
                {
                    if (DevDry.On) return B("device", "출력 장치: Speakers", new() { ["type"] = "audio_device", ["device"] = "Speakers" });
                    bool cap = (bool?)a["capture"] == true; var (id, name) = Audio.DefaultDevice(cap);
                    return id == null ? null : B("device", I18n.T("출력 장치: ") + name, new() { ["type"] = "audio_device", ["device"] = id, ["capture"] = cap });
                }
                case "renow_mixer" when (string)a["mute"] == "toggle": return B("renow", "Rewynd 음소거 되돌리기", a.DeepClone().AsObject());
                case "media" when (string)a["action"] is null or "playpause": return B("media", "재생/일시정지 다시 바꾸기", new() { ["type"] = "media", ["action"] = "playpause" });
                case "replay" when (string)a["op"] == "toggle": return B("buffer", "리플레이 버퍼 다시 바꾸기", a.DeepClone().AsObject());
                // 잘못 누른 끄기: 아직 꺼지기 전이면 취소
                case "power" when (string)a["action"] is "shutdown" or "restart": p.Until = DateTime.Now.AddSeconds(SystemControl.OffSeconds); return B("power", "PC 끄기 취소", new() { ["type"] = "power", ["action"] = "cancel" });
                case "window" when (string)a["op"] is "minimize" or "maximize" or "topmost":
                    if (DevDry.On) return B("window", "창을 원래대로", new() { ["type"] = "window", ["op"] = (string)a["op"], ["app"] = (string)a["app"] });
                    return WindowControl.Snapshot(a) is { } w ? new() { Kind = "window", Text = "창을 원래대로", Do = () => { w(); return Task.CompletedTask; } } : null;
                case "timer" or "count":
                {
                    var (m, k) = Marks.Peek(a, key); if (k == null) return null; var was = Marks.State(a, key).T;
                    return new() { Kind = "mark:" + k, Text = type == "timer" && (m is null or { Running: false, Spent: 0 }) ? "타이머 시작 전" : string.Format(I18n.T(type == "count" ? "세던 수 {0}" : "타이머 {0}"), was), Do = () => { Marks.Put(k, m); return Task.CompletedTask; } };
                }
            }
        }
        catch (Exception ex) { Log.Write("되돌릴 상태를 읽지 못함: " + ex.Message); }
        await Task.CompletedTask; return null;
    }
    public static void Done(Back b) { var p = _cur.Value; if (b == null || p == null) return; lock (_lock) if (p.Backs.All(x => x.Kind != b.Kind)) p.Backs.Add(b); }   // 같은 것을 여러 번 바꿨으면 맨 처음 상태만

    /// <summary>켜기/끄기 버튼의 켜짐 표시도 함께 되돌린다</summary>
    public static void Also(Press p, string kind, Func<Task> undo) { if (p == null) return; lock (_lock) if (p.Backs.Count > 0 && p.Backs.All(x => x.Kind != kind)) p.Backs.Add(new() { Kind = kind, Do = undo }); }

    static bool Can(Press p) => !p.Undone && !p.Undoing && p.Backs.Any(b => b.Text != null) && DateTime.Now < p.Until && DateTime.Now - p.Last < Keep;
    /// <summary>되돌리면 어떻게 되는지 (없으면 null)</summary>
    public static string Offer(Press p)
    {
        if (p == null) return null;
        lock (_lock)
        {
            if (!Can(p)) return null;
            var t = p.Backs.Where(b => b.Text != null).Select(b => I18n.T(b.Text)).ToList();
            return string.Join(", ", t.Take(3)) + (t.Count > 3 ? " …" : "") + (p.Steps > t.Count && p.Times == 1 ? " " + string.Format(I18n.T("({0}단계 가운데 되돌릴 수 있는 {1}개)"), p.Steps, t.Count) : "");
        }
    }

    public static async Task<string> Undo(int n)
    {
        Press p; List<Back> l; string what;
        lock (_lock)
        {
            p = _all.FirstOrDefault(x => x.N == n) ?? throw new KeyNotFoundException("기록에 없는 누름입니다");
            if (p.Undone) throw new InvalidOperationException("이미 되돌렸습니다");
            if (!Can(p)) throw new InvalidOperationException("되돌릴 수 있는 시간이 지났습니다");
            p.Undoing = true; l = p.Backs.AsEnumerable().Reverse().ToList();
        }
        what = string.Join(", ", p.Backs.Where(b => b.Text != null).Select(b => I18n.T(b.Text)));
        var was = _cur.Value; _cur.Value = null; string bad = null;
        try { foreach (var b in l) try { await b.Do(); } catch (Exception ex) { bad ??= ex.Message; } }
        finally { _cur.Value = was; StateWatch.Forget(); lock (_lock) { p.Undoing = false; p.Undone = bad == null; } }
        return bad == null ? I18n.T("되돌림") + ": " + what : throw new InvalidOperationException(bad);
    }

    public static List<Press> List() { lock (_lock) return _all.AsEnumerable().Reverse().ToList(); }
    public static void Clear() { lock (_lock) _all.Clear(); }
    public static object View() => new { on = On, items = List().Take(100).Select(p => new { n = p.N, at = new DateTimeOffset(p.At).ToUnixTimeMilliseconds(), by = p.By, label = p.Label, what = p.What, message = p.Message, ok = p.Ok, times = p.Times, undone = p.Undone, undo = Offer(p) }) };
}
