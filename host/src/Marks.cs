using System.Text.Json.Nodes;

namespace PcLink;

/// <summary>
/// 타이머 · 스톱워치(type=timer) 와 세기(type=count) 버튼. 값은 PC 가 가지고 있어 폰 · 시계 · 서브 모니터가 같은 것을 보고, TapDeck 을 다시 켜도 이어진다.
///   timer: op toggle(기본: 시작 · 잠깐 멈춤) · start(처음부터) · reset · add(by 초 더하기) · sec · up(스톱워치) · title · done(끝나면 할 동작) · name
///   count: op add(기본, by) · set(to) · name
/// name 이 같으면 여러 버튼이 한 값을 함께 쓴다. 비우면 그 버튼만의 값. 길게 누르기 동작이 없는 버튼은 길게 누르면 처음으로
/// </summary>
public static class Marks
{
    public sealed class Mark
    {
        public string Kind { get; set; } = "timer";
        public int Value { get; set; }
        public bool Running { get; set; }
        public bool Done { get; set; }
        public bool Up { get; set; }
        public int Sec { get; set; } = 300;
        /// <summary>지금까지 흐른 시간(멈춰 있을 때까지) · 마지막으로 시작한 때</summary>
        public double Spent { get; set; }
        public DateTime From { get; set; }
        public string Title { get; set; } = "";
        public string Then { get; set; }
        public Mark Copy() => (Mark)MemberwiseClone();
        public double SpentAt(DateTime now) => Spent + (Running ? Math.Max(0, (now - From).TotalSeconds) : 0);
        public double Left(DateTime now) => Math.Max(0, Sec - SpentAt(now));
    }

    static Dictionary<string, Mark> _all; static readonly object _lock = new(); static System.Threading.Timer _due;
    static string FilePath => Path.Combine(HostConfig.Dir, "marks.json");
    /// <summary>시험에서 시각을 바꿔 보려고</summary>
    public static Func<DateTime> Now = () => DateTime.UtcNow;
    /// <summary>타이머가 끝남: 제목 · 이어서 할 동작</summary>
    public static Action<string, JsonNode> Finished = (title, then) =>
    {
        Program.Notify(title.Length > 0 ? title : I18n.T("타이머"), I18n.T("시간이 다 됐습니다"));
        if (then != null) Task.Run(async () => { try { await Program.Deck.Run(then); } catch (Exception ex) { Log.Write("타이머 뒤 동작 실패: " + ex.Message); } });
    };

    static Dictionary<string, Mark> All()
    {
        if (_all != null) return _all;
        _all = SafeFile.Read(FilePath, s => System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Mark>>(s)).value ?? new();
        foreach (var k in _all.Where(x => x.Value == null).Select(x => x.Key).ToList()) _all.Remove(k);
        return _all;
    }
    /// <summary>켤 때: 지난번에 돌던 타이머가 있을 때만 이어 간다. 꺼져 있는 동안 끝난 것은 끝났다고만 보인다 (동작은 하지 않음)</summary>
    public static void Start()
    {
        if (BootAgent.IsAgent || !File.Exists(FilePath)) return;
        lock (_lock) { foreach (var m in All().Values) if (m.Running && !m.Up && m.Left(Now()) <= 0) { m.Running = false; m.Done = true; m.Spent = m.Sec; } Arm(); }
    }
    static void Save() { if (Program.Cfg == null) return; try { SafeFile.Write(FilePath, System.Text.Json.JsonSerializer.Serialize(_all)); } catch (Exception ex) { Log.Write("타이머 저장 실패: " + ex.Message); } }

    /// <summary>다음으로 끝날 타이머에 맞춰 한 번만 깨어난다 (도는 타이머가 없으면 아무것도 하지 않음)</summary>
    static void Arm()
    {
        var now = Now(); var l = All().Values.Where(m => m.Kind == "timer" && m.Running && !m.Up).Select(m => m.Left(now)).ToList();
        if (l.Count == 0) { _due?.Dispose(); _due = null; return; }
        long ms = (long)Math.Min(l.Min() * 1000 + 30, 24 * 3600_000.0);
        if (_due == null) _due = new(_ => Tick(), null, ms, Timeout.Infinite); else _due.Change(ms, Timeout.Infinite);
    }
    public static void Tick()
    {
        var done = new List<Mark>();
        lock (_lock)
        {
            foreach (var m in All().Values) if (m.Kind == "timer" && m.Running && !m.Up && m.Left(Now()) <= 0) { m.Running = false; m.Done = true; m.Spent = m.Sec; done.Add(m.Copy()); }
            if (done.Count > 0) Save();
            Arm();
        }
        foreach (var m in done) try { JsonNode then = null; try { then = m.Then == null ? null : JsonNode.Parse(m.Then); } catch { } Finished(m.Title, then); } catch { }
    }

    static int Int(JsonNode n, int def) => int.TryParse(n?.ToString(), out int v) ? v : def;
    public static bool Is(JsonNode a) => (a as JsonObject)?["type"]?.ToString() is "timer" or "count";
    static bool Trial(string key) => key == null || key.StartsWith("dialog|") || key.StartsWith("editor|");
    /// <summary>이 동작이 쓰는 값의 이름: name 이 있으면 그것, 없으면 그 버튼</summary>
    public static string KeyOf(JsonNode a, string key)
    {
        string n = ((a as JsonObject)?["name"]?.ToString() ?? "").Trim(); if (n.Length > 0) return a["type"] + ":" + n.ToLowerInvariant();
        int i = key?.LastIndexOf('/') ?? -1; return i > 0 && key[(i + 1)..] is "long" or "double" or "triple" or "deep" or "left" or "right" or "press" ? key[..i] : key;
    }
    /// <summary>길게 누르기를 정하지 않은 타이머 · 세기 버튼: 처음으로</summary>
    public static JsonObject Reset(JsonNode a)
    {
        if (!Is(a)) return null;
        var r = a.DeepClone().AsObject(); if ((string)a["type"] == "timer") r["op"] = "reset"; else { r["op"] = "set"; r["to"] = Int(a["from"], 0); } return r;
    }

    public static string Clock(double s) { int n = (int)Math.Ceiling(s - 0.001); return n >= 3600 ? $"{n / 3600}:{n / 60 % 60:00}:{n % 60:00}" : $"{n / 60}:{n % 60:00}"; }
    static string Text(Mark m, DateTime now) => m.Kind == "count" ? m.Value.ToString() : m.Up ? Clock(Math.Floor(m.SpentAt(now))) : Clock(m.Left(now));

    public static (Mark before, string key) Peek(JsonNode a, string key) { key = KeyOf(a, key); if (Trial(key)) return (null, null); lock (_lock) return (All().GetValueOrDefault(key)?.Copy(), key); }
    public static void Put(string key, Mark m) { lock (_lock) { if (m == null) All().Remove(key); else All()[key] = m.Copy(); Save(); Arm(); } }

    public static string Run(JsonNode a, string key)
    {
        string type = (string)a["type"], op = a["op"]?.ToString() ?? ""; key = KeyOf(a, key);
        if (type == "count")
        {
            int by = Int(a["by"], 1), to = Int(a["to"], 0);
            if (Trial(key)) return op == "set" ? string.Format(I18n.T("버튼을 누르면 {0} 으로 맞춥니다"), to) : string.Format(I18n.T("버튼을 누르면 {0} 만큼 셉니다"), by.ToString("+#;-#;0"));
            lock (_lock)
            {
                if (!All().TryGetValue(key, out var m) || m.Kind != "count") m = All()[key] = new Mark { Kind = "count", Value = Int(a["from"], 0) };
                m.Value = op == "set" ? to : (int)Math.Clamp((long)m.Value + by, -999_999_999, 999_999_999); Save(); return m.Value.ToString();
            }
        }
        int sec = Math.Clamp(Int(a["sec"], 300), 1, 24 * 3600); bool up = a["up"]?.ToString() is "true" or "True";
        if (Trial(key)) return up ? "버튼을 누르면 스톱워치가 돕니다" : string.Format(I18n.T("버튼을 누르면 {0} 타이머가 돕니다"), Clock(sec));
        string title = (a["title"]?.ToString() ?? "").Trim(), then = (a["done"] as JsonObject)?["type"] != null ? a["done"].ToJsonString() : null;
        lock (_lock)
        {
            var now = Now();
            if (!All().TryGetValue(key, out var m) || m.Kind != "timer") m = All()[key] = new Mark { Sec = sec, Up = up, Title = title, Then = then };
            if (op != "add" && op != "reset" || !m.Running) { m.Up = up; if (!m.Running && m.Spent == 0) m.Sec = sec; if (then != null) m.Then = then; if (title.Length > 0) m.Title = title; }
            void Zero() { m.Running = m.Done = false; m.Spent = 0; m.Sec = sec; }
            string say;
            switch (op)
            {
                case "reset": Zero(); say = "처음으로: {0}"; break;
                case "start": Zero(); m.Running = true; m.From = now; say = "시작: {0}"; break;
                case "add":
                    if (m.Done) { Zero(); m.Sec = 0; }
                    m.Sec = (int)Math.Clamp((long)m.Sec + Int(a["by"], 60), 1, 24 * 3600); if (!m.Running) { m.Running = true; m.From = now; }
                    say = "남은 시간 {0}"; break;
                default:
                    if (m.Done) { Zero(); say = "처음으로: {0}"; }
                    else if (m.Running) { m.Spent = m.SpentAt(now); m.Running = false; say = "잠깐 멈춤: {0}"; }
                    else { m.Running = true; m.From = now; say = m.Spent > 0 ? "이어서: {0}" : "시작: {0}"; }
                    break;
            }
            Save(); Arm(); return string.Format(I18n.T(say), Text(m, now));
        }
    }

    /// <summary>버튼에 보일 것: on(가는 중) · off(멈춤) · done(끝남). 글자는 남은 시간이나 센 수</summary>
    public static StateWatch.St State(JsonNode a, string key)
    {
        string type = a["type"]?.ToString(); key = KeyOf(a, key);
        lock (_lock)
        {
            if (key == null || !All().TryGetValue(key, out var m) || m.Kind != type)
                return new("off", type == "count" ? Int(a["from"], 0).ToString() : a["up"]?.ToString() is "true" or "True" ? "0:00" : Clock(Math.Clamp(Int(a["sec"], 300), 1, 24 * 3600)));
            return new(m.Done ? "done" : m.Running ? "on" : "off", Text(m, Now()));
        }
    }
}
